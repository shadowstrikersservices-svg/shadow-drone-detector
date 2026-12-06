using System.Text.Json;
using System.Text.Json.Serialization;
using Android.App;
using Android.Content.PM;
using Android.OS;
using Android.Widget;
using Shadow.Acoustic;

namespace Shadow.Detector.Android;

[Activity(Label = "Shadow Detector", MainLauncher = true, Exported = true)]
public class MainActivity : Activity
{
    private const int AudioRequest = 20;
    private TextView? _output;
    private CancellationTokenSource? _listen;
    private readonly JsonSerializerOptions _json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        RequestPermissions(new[] { global::Android.Manifest.Permission.RecordAudio }, AudioRequest);

        var scroll = new ScrollView(this);
        var layout = new LinearLayout(this) { Orientation = Orientation.Vertical };
        layout.SetPadding(48, 48, 48, 48);

        var title = new TextView(this)
        {
            Text = "Listen reads the mic. Probe plays one short chirp, ignores the speaker hit, and keeps the return."
        };
        var listen = new Button(this) { Text = "Listen" };
        var probe = new Button(this) { Text = "Probe" };
        var stop = new Button(this) { Text = "Stop" };
        _output = new TextView(this) { Text = "Waiting." };

        listen.Click += async (_, _) => await RunListen();
        probe.Click += async (_, _) => await RunProbe();
        stop.Click += (_, _) => _listen?.Cancel();

        layout.AddView(title);
        layout.AddView(listen);
        layout.AddView(probe);
        layout.AddView(stop);
        layout.AddView(_output);
        scroll.AddView(layout);
        SetContentView(scroll);
    }

    private async Task RunProbe()
    {
        if (!HasMicPermission())
            return;

        StopListen();
        Show("Playing one chirp.");
        try
        {
            var sensor = new AcousticSensor();
            var result = await new AcousticSession(sensor, new AndroidDuplex(sensor)).ProbeAsync();
            Show(Summary(result));
            Save(result);
        }
        catch (Exception ex)
        {
            Show(ex.Message);
        }
    }

    private async Task RunListen()
    {
        if (!HasMicPermission())
            return;

        StopListen();
        _listen = new CancellationTokenSource();
        var token = _listen.Token;
        Show("Listening. Press Stop to end.");
        try
        {
            var sensor = new AcousticSensor();
            var session = new AcousticSession(sensor, new AndroidDuplex(sensor));
            await foreach (var frame in session.ListenAsync(token))
            {
                Show(Summary(frame));
                Save(frame);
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
    }

    private void StopListen()
    {
        _listen?.Cancel();
        _listen = null;
    }

    private bool HasMicPermission()
    {
        if (CheckSelfPermission(global::Android.Manifest.Permission.RecordAudio) == Permission.Granted)
            return true;

        RequestPermissions(new[] { global::Android.Manifest.Permission.RecordAudio }, AudioRequest);
        Show("Allow the microphone, then try again.");
        return false;
    }

    private void Show(string text)
    {
        RunOnUiThread(() =>
        {
            if (_output != null)
                _output.Text = text;
        });
    }

    private void Save(AcousticReturn result)
    {
        var path = Path.Combine(FilesDir!.AbsolutePath, "last-return.json");
        File.WriteAllText(path, JsonSerializer.Serialize(result, _json));
    }

    private static string Summary(AcousticReturn result)
    {
        var echo = result.EchoDetected
            ? $"echo {result.EchoDelayMs:0.0} ms, {result.EchoLevelDbfs:0.0} dBFS, range {result.RangeMeters:0.0} m"
            : "no echo";
        return $"{result.Mode.ToString().ToLowerInvariant()}\n" +
               $"speaker ignored: {result.SpeakerPulseIgnored}\n" +
               $"return acknowledged: {result.ReturnAcknowledged}\n" +
               $"level: {result.ResidualLevelDbfs:0.0} dBFS\n" +
               $"samples: {result.Residual.Length}\n" +
               echo + "\n" +
               "Full samples saved in last-return.json.";
    }
}
