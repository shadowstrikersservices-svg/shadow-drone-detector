using System.Text.Json;
using System.Text.Json.Serialization;
using Shadow.Acoustic;
#if WINDOWS
using Shadow.Detector;
using Shadow.Wasapi;
#else
using Shadow.Pulse;
#endif

var json = new JsonSerializerOptions
{
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
};

var mode = args.Length == 0 ? "probe" : args[0];
if (mode is not ("listen" or "probe"))
{
    Console.Error.WriteLine("usage: shadow-detector [listen|probe]");
    return 2;
}

if (args.Length == 0)
    Console.Error.WriteLine("shadow-detector probe");

#if WINDOWS
RadarHost.Run(cancel => RunSession(mode, json, cancel));
return 0;
#else
using var cancel = new CancellationTokenSource();
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cancel.Cancel();
};

try
{
    await RunSession(mode, json, cancel.Token);
    return 0;
}
catch (OperationCanceledException)
{
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}
#endif

async Task RunSession(string mode, JsonSerializerOptions json, CancellationToken cancel)
{
    IAcousticDuplex duplex =
#if WINDOWS
        new WasapiDuplex();
#else
        LinuxAudio.Open();
#endif
    var session = new AcousticSession(new AcousticSensor(), duplex);
    var seenAccessPoints = new List<AccessPoint>();
    var nextAccessScan = DateTime.UtcNow;

    if (mode == "probe")
    {
        while (!cancel.IsCancellationRequested)
        {
            var started = DateTime.UtcNow;
            double pingSpeed = AcousticSensor.DefaultPingSpeed;
#if WINDOWS
            pingSpeed = RadarHost.PingSpeed;
            session.SetEchoSensitivity(RadarHost.EchoSensitivity);
#else
            session.SetEchoSensitivity(0.55);
#endif
            var interval = AcousticSensor.PingInterval(pingSpeed);
            try
            {
                var result = await session.ProbeAsync(cancel);
                Console.WriteLine(JsonSerializer.Serialize(result, json));
                PublishRadar(result);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.Message);
#if WINDOWS
                RadarHost.ShowFault(ex.Message);
#endif
            }

            ShowAudioRoute();
            var wait = interval - (DateTime.UtcNow - started);
            if (wait < TimeSpan.Zero)
                wait = TimeSpan.Zero;
            await Task.Delay(wait, cancel);
        }

        return;
    }

    while (!cancel.IsCancellationRequested)
    {
        try
        {
            await foreach (var frame in session.ListenAsync(cancel))
            {
                Console.WriteLine(JsonSerializer.Serialize(frame, json));
                PublishRadar(frame);
                ShowAudioRoute();
            }

            break;
        }
        catch (OperationCanceledException)
        {
            break;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
#if WINDOWS
            RadarHost.ShowFault(ex.Message);
#endif
            await Task.Delay(1000, cancel);
        }
    }

    void PublishRadar(AcousticReturn result)
    {
        if (DateTime.UtcNow >= nextAccessScan)
        {
            nextAccessScan = DateTime.UtcNow.AddSeconds(2);
#if WINDOWS
            seenAccessPoints = WlanList.Read();
#else
            seenAccessPoints = [];
#endif
        }

        var picture = DroneRadar.Select(result.EchoDetected, result.EchoLevelDbfs, result.RangeMeters, seenAccessPoints);
        if (picture.Drones.Count == 0)
        {
            Console.Error.WriteLine($"radar  no contacts  wifi hidden {picture.HiddenWifi}  portals hidden {picture.HiddenPortals}  mesh hidden {picture.HiddenMesh}");
        }
        else
        {
            foreach (var drone in picture.Drones)
            {
                var military = drone.Military ? " military" : "";
                var fix = drone.Pinned ? "pinned" : "unpinned";
                Console.Error.WriteLine($"radar  {drone.Kind}  {drone.Domain}{military}  {fix}  cell {drone.CellColumn},{drone.CellRow}  {drone.Name}  {drone.Why}");
            }
        }

#if WINDOWS
        RadarHost.Show(picture);
        string? route = duplex is WasapiDuplex audio ? audio.RouteLabel : null;
        RadarLink.Publish(picture, route, RadarHost.PingSpeed, RadarHost.EchoSensitivity);
#else
        Shadow.Detector.RadarLink.Publish(picture, null, null, null);
#endif
    }

    void ShowAudioRoute()
    {
#if WINDOWS
        if (duplex is WasapiDuplex audio)
        {
            RadarHost.ShowRoute(audio.RouteLabel);
            if (string.IsNullOrEmpty(audio.LastError))
                RadarHost.ClearFault();
            else
                RadarHost.ShowFault(audio.LastError);
        }
#endif
    }
}
