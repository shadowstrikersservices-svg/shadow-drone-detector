using System.Text.Json;
using System.Text.Json.Serialization;
using Shadow.Acoustic;
#if WINDOWS
using Shadow.Wasapi;
#else
using Shadow.Pulse;
#endif

var json = new JsonSerializerOptions
{
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
};

if (args.Length != 1 || args[0] is not ("listen" or "probe"))
{
    Console.Error.WriteLine("usage: shadow-detector listen | probe");
    return 2;
}

using var cancel = new CancellationTokenSource();
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cancel.Cancel();
};

IAcousticDuplex duplex =
#if WINDOWS
    new WasapiDuplex();
#else
    new PulseDuplex();
#endif
var session = new AcousticSession(new AcousticSensor(), duplex);

try
{
    if (args[0] == "probe")
    {
        var interval = TimeSpan.FromSeconds(3);
        while (!cancel.IsCancellationRequested)
        {
            var started = DateTime.UtcNow;
            var result = await session.ProbeAsync(cancel.Token);
            Console.WriteLine(JsonSerializer.Serialize(result, json));
            var wait = interval - (DateTime.UtcNow - started);
            if (wait < TimeSpan.Zero)
                wait = TimeSpan.Zero;
            await Task.Delay(wait, cancel.Token);
        }

        return 0;
    }

    await foreach (var frame in session.ListenAsync(cancel.Token))
        Console.WriteLine(JsonSerializer.Serialize(frame, json));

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
