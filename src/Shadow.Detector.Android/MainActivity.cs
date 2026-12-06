using System.Text.Json;
using System.Text.Json.Serialization;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Media.Projection;
using Android.OS;
using Android.Views;
using Android.Widget;
using Shadow.Acoustic;

namespace Shadow.Detector.Android;

[Activity(Label = "Shadow Detector", MainLauncher = true, Exported = true, ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize)]
public class MainActivity : Activity
{
    private const int AudioRequest = 20;
    private const int ProjectionRequest = 21;
    private const int LogLines = 8;
    private static readonly TimeSpan ProbeInterval = TimeSpan.FromSeconds(3);

    private TextView? _status;
    private TextView? _detail;
    private TextView? _logView;
    private ProgressBar? _meter;
    private RadarView? _radar;
    private DateTime _nextApScan = DateTime.MinValue;
    private List<AccessPoint> _accessPoints = [];
    private CancellationTokenSource? _run;
    private MediaProjection? _projection;
    private int _runId;
    private bool _probeAfterConsent;
    private int _busy;
    private string? _lastJson;
    private readonly Queue<string> _lines = new();
    private readonly JsonSerializerOptions _json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        Window?.AddFlags(WindowManagerFlags.KeepScreenOn);
        RequestNeededPermissions();

        var scroll = new ScrollView(this);
        var layout = new LinearLayout(this) { Orientation = Orientation.Vertical };
        layout.SetPadding(48, 48, 48, 48);

        layout.AddView(new TextView(this)
        {
            Text = "Shadow Detector 1.5. 12 by 12 radar. Drones, mesh on drones, balloons, planes, jets, and land, sea, and military vehicles. The schematic turns once every 18 seconds."
        });
        _status = new TextView(this) { Text = "Idle" };
        _meter = new ProgressBar(this, null, global::Android.Resource.Attribute.ProgressBarStyleHorizontal)
        {
            Max = 100,
            Progress = 0
        };
        _detail = new TextView(this) { Text = "Waiting." };
        _logView = new TextView(this) { Text = "" };

        var listen = new Button(this) { Text = "Listen" };
        var probe = new Button(this) { Text = "Probe" };
        var stop = new Button(this) { Text = "Stop" };
        var share = new Button(this) { Text = "Share last return" };

        listen.Click += (_, _) => StartCommand(probe: false);
        probe.Click += (_, _) => StartCommand(probe: true);
        stop.Click += (_, _) => _run?.Cancel();
        share.Click += (_, _) => ShareLast();

        layout.AddView(_status);
        layout.AddView(_meter);
        float density = Resources?.DisplayMetrics?.Density ?? 2f;
        _radar = new RadarView(this)
        {
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, (int)(460 * density))
        };
        layout.AddView(_radar);
        layout.AddView(_detail);
        layout.AddView(listen);
        layout.AddView(probe);
        layout.AddView(stop);
        layout.AddView(share);
        layout.AddView(_logView);
        scroll.AddView(layout);
        SetContentView(scroll);
    }

    private void StartCommand(bool probe)
    {
        if (!HasMicPermission())
            return;

        _run?.Cancel();
        _run = new CancellationTokenSource();
        _probeAfterConsent = probe;
        if (OperatingSystem.IsAndroidVersionAtLeast(29))
        {
            StartHoldService();
            var manager = (MediaProjectionManager?)GetSystemService(MediaProjectionService);
            if (manager != null)
            {
                Show(probe ? "Allow the capture prompt. The chirp then repeats every 3 seconds." : "Allow the capture prompt, then listening starts.");
                StartActivityForResult(manager.CreateScreenCaptureIntent(), ProjectionRequest);
                return;
            }
        }

        if (probe)
            _ = RunProbe(null);
        else
            _ = RunListen(null);
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode != ProjectionRequest)
            return;

        MediaProjection? projection = null;
        if (resultCode == Result.Ok && data != null && OperatingSystem.IsAndroidVersionAtLeast(29))
        {
            try
            {
                StartHoldService();
                var manager = (MediaProjectionManager?)GetSystemService(MediaProjectionService);
                projection = manager?.GetMediaProjection((int)resultCode, data);
                projection?.RegisterCallback(new StopCallback(), null);
            }
            catch (Exception ex)
            {
                Show(ex.Message);
                projection = null;
            }
        }

        if (_probeAfterConsent)
            _ = RunProbe(projection);
        else
            _ = RunListen(projection);
    }

    private async Task RunProbe(MediaProjection? projection)
    {
        var token = _run?.Token ?? CancellationToken.None;
        try
        {
            while (Volatile.Read(ref _busy) == 1)
                await Task.Delay(50, token);
        }
        catch (System.OperationCanceledException)
        {
            projection?.Stop();
            return;
        }

        if (Interlocked.Exchange(ref _busy, 1) == 1)
        {
            projection?.Stop();
            return;
        }

        int runId = Interlocked.Increment(ref _runId);
        ReplaceProjection(projection);
        var duplex = new AndroidDuplex(new AcousticSensor(), _projection);
        var session = new AcousticSession(new AcousticSensor(), duplex);
        Show("Probe ping every 3 seconds. Press Stop to end.");
        try
        {
            while (!token.IsCancellationRequested)
            {
                var started = DateTime.UtcNow;
                var result = await session.ProbeAsync(token);
                Accept(result, duplex.SpeakerTap);
                var wait = ProbeInterval - (DateTime.UtcNow - started);
                if (wait < TimeSpan.Zero)
                    wait = TimeSpan.Zero;
                await Task.Delay(wait, token);
            }
        }
        catch (System.OperationCanceledException)
        {
            Show("Stopped.");
        }
        catch (Exception ex)
        {
            Show(ex.Message);
        }
        finally
        {
            FinishRun(runId);
        }
    }

    private async Task RunListen(MediaProjection? projection)
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1)
        {
            projection?.Stop();
            return;
        }

        int runId = Interlocked.Increment(ref _runId);
        ReplaceProjection(projection);
        _run ??= new CancellationTokenSource();
        var token = _run.Token;
        var duplex = new AndroidDuplex(new AcousticSensor(), _projection);
        Show("Listening. Press Stop to end.");
        try
        {
            var session = new AcousticSession(new AcousticSensor(), duplex);
            await foreach (var frame in session.ListenAsync(token))
                Accept(frame, duplex.SpeakerTap);
        }
        catch (System.OperationCanceledException)
        {
            Show("Stopped.");
        }
        catch (Exception ex)
        {
            Show(ex.Message);
        }
        finally
        {
            FinishRun(runId);
        }
    }

    private void FinishRun(int runId)
    {
        Interlocked.Exchange(ref _busy, 0);
        if (Volatile.Read(ref _runId) == runId)
            ReleaseProjection();
    }

    private void Accept(AcousticReturn result, bool speakerTap)
    {
        var line = JsonSerializer.Serialize(result, _json);
        _lastJson = line;
        AppendLog(line, result);
        UpdateRadar(result);
        var echo = result.Mode == AcousticMode.Probe
            ? result.EchoDetected
                ? $"echo {result.EchoDelayMs:0.0} ms   {result.EchoLevelDbfs:0.0} dBFS   range {result.RangeMeters:0.0} m"
                : "no echo"
            : "";
        var text = $"{result.Mode.ToString().ToLowerInvariant()}\n" +
                   $"speaker tap: {(speakerTap ? "on" : "off")}\n" +
                   $"speaker ignored: {result.SpeakerPulseIgnored}\n" +
                   $"return acknowledged: {result.ReturnAcknowledged}\n" +
                   $"level: {result.ResidualLevelDbfs:0.0} dBFS\n" +
                   $"samples: {result.Residual.Length}\n" +
                   echo;
        var meter = (int)Math.Clamp((result.ResidualLevelDbfs + 80.0) / 80.0 * 100.0, 0, 100);
        RunOnUiThread(() =>
        {
            if (_status != null)
                _status.Text = result.Mode == AcousticMode.Listen ? "Listening" : "Probe";
            if (_meter != null)
                _meter.Progress = meter;
            if (_detail != null)
                _detail.Text = text;
            if (_logView != null)
                _logView.Text = string.Join("\n", _lines);
        });
    }

    private void AppendLog(string jsonLine, AcousticReturn result)
    {
        _lines.Enqueue($"{DateTime.Now:HH:mm:ss}  {result.Mode.ToString().ToLowerInvariant()}  {(result.SpeakerPulseIgnored ? "speaker ignored" : "speaker left")}  {result.ResidualLevelDbfs:0.0} dBFS");
        while (_lines.Count > LogLines)
            _lines.Dequeue();

        var directory = FilesDir?.AbsolutePath;
        if (string.IsNullOrEmpty(directory))
            return;

        File.WriteAllText(Path.Combine(directory, "last-return.json"), jsonLine);
        File.AppendAllText(Path.Combine(directory, "returns.jsonl"), jsonLine + "\n");
    }

    private void ShareLast()
    {
        if (string.IsNullOrEmpty(_lastJson))
        {
            Show("No return yet.");
            return;
        }

        var share = new Intent(Intent.ActionSend);
        share.SetType("application/json");
        share.PutExtra(Intent.ExtraSubject, "Shadow Detector return");
        share.PutExtra(Intent.ExtraText, _lastJson);
        StartActivity(Intent.CreateChooser(share, "Share return"));
    }

    private void ReplaceProjection(MediaProjection? projection)
    {
        ReleaseProjection();
        _projection = projection;
    }

    private void ReleaseProjection()
    {
        var projection = _projection;
        _projection = null;
        try
        {
            projection?.Stop();
        }
        catch (Exception)
        {
        }

        StopService(new Intent(this, typeof(ProjectionHoldService)));
    }

    private void StartHoldService()
    {
        var intent = new Intent(this, typeof(ProjectionHoldService));
        if (OperatingSystem.IsAndroidVersionAtLeast(26))
            StartForegroundService(intent);
        else
            StartService(intent);
    }

    private void RequestNeededPermissions()
    {
        var needed = new List<string>
        {
            global::Android.Manifest.Permission.RecordAudio,
            global::Android.Manifest.Permission.AccessFineLocation
        };
        if (OperatingSystem.IsAndroidVersionAtLeast(33))
        {
            needed.Add(global::Android.Manifest.Permission.PostNotifications);
            needed.Add(global::Android.Manifest.Permission.NearbyWifiDevices);
        }

        if (needed.Any(permission => CheckSelfPermission(permission) != Permission.Granted))
            RequestPermissions(needed.ToArray(), AudioRequest);
    }

    private bool HasMicPermission()
    {
        if (CheckSelfPermission(global::Android.Manifest.Permission.RecordAudio) == Permission.Granted)
            return true;

        RequestNeededPermissions();
        Show("Allow the microphone, then try again.");
        return false;
    }

    private void UpdateRadar(AcousticReturn result)
    {
        if (DateTime.UtcNow >= _nextApScan)
        {
            _nextApScan = DateTime.UtcNow.AddSeconds(2);
            _accessPoints = ApScan.Read();
        }

        var picture = DroneRadar.Select(result.EchoDetected, result.EchoLevelDbfs, result.RangeMeters, _accessPoints);
        RunOnUiThread(() => _radar?.SetPicture(picture));
    }

    private void Show(string text)
    {
        RunOnUiThread(() =>
        {
            if (_detail != null)
                _detail.Text = text;
            if (text is "Stopped." or "Waiting." && _status != null)
                _status.Text = "Idle";
        });
    }

    protected override void OnDestroy()
    {
        _run?.Cancel();
        ReleaseProjection();
        base.OnDestroy();
    }

    private sealed class StopCallback : MediaProjection.Callback
    {
    }
}
