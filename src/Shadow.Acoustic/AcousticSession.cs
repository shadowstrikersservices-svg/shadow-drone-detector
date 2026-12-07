namespace Shadow.Acoustic;

public sealed class AcousticSession
{
    private readonly AcousticSensor _sensor;
    private readonly IAcousticDuplex _duplex;

    public AcousticSession(AcousticSensor sensor, IAcousticDuplex duplex)
    {
        _sensor = sensor;
        _duplex = duplex;
    }

    public void SetEchoSensitivity(double sensitivity) =>
        _sensor.EchoSensitivity = Math.Clamp(sensitivity, 0, 1);

    public async Task<AcousticReturn> ProbeAsync(CancellationToken cancellationToken = default)
    {
        var pulse = _sensor.CreatePulse();
        int recordSamples = AcousticSensor.SampleRate * AcousticSensor.ProbeRecordMilliseconds / 1000;
        var captured = await _duplex.ProbeAsync(pulse, recordSamples, cancellationToken);
        return _sensor.ProcessProbe(captured.Mic, captured.Loopback, pulse);
    }

    public async IAsyncEnumerable<AcousticReturn> ListenAsync(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        int frameSamples = AcousticSensor.SampleRate / 10;
        await foreach (var captured in _duplex.ListenAsync(frameSamples, cancellationToken))
            yield return _sensor.ProcessListen(captured.Mic, captured.Loopback);
    }
}
