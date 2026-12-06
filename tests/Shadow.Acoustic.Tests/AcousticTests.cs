using Shadow.Acoustic;
using Xunit;

namespace Shadow.Acoustic.Tests;

public class AcousticTests
{
    private readonly AcousticSensor _sensor = new();

    [Fact]
    public void ProbeIgnoresDirectPathAndReportsEcho()
    {
        var pulse = _sensor.CreatePulse();
        var (mic, loopback, onset) = Recording(pulse, directScale: 0.8f, echoScale: 0.25f);

        var result = _sensor.ProcessProbe(mic, loopback, pulse);

        Assert.True(result.SpeakerPulseIgnored);
        Assert.True(result.ReturnAcknowledged);
        Assert.True(result.EchoDetected);
        Assert.Equal(AcousticMode.Probe, result.Mode);
        Assert.Equal(mic.Length, result.Residual.Length);
        Assert.InRange(result.EchoDelayMs!.Value, 39, 41);
        Assert.InRange(result.RangeMeters!.Value, 6.7, 7.1);

        float expectedPeak = 0;
        for (int i = 0; i < pulse.Length; i++)
            expectedPeak = Math.Max(expectedPeak, Math.Abs(pulse[i] * 0.25f));
        Assert.InRange(result.EchoLevelDbfs!.Value, Dbfs(expectedPeak) - 1.5, Dbfs(expectedPeak) + 0.5);

        int direct = onset + Ms(1);
        for (int i = 0; i < pulse.Length; i++)
            Assert.Equal(0f, result.Residual[direct + i]);

        int echo = onset + Ms(40);
        for (int i = 0; i < pulse.Length; i++)
            Assert.Equal(pulse[i] * 0.25, result.Residual[echo + i], precision: 4);
    }

    [Fact]
    public void ProbeWithNoEchoStillReturnsResidual()
    {
        var pulse = _sensor.CreatePulse();
        var (mic, loopback, _) = Recording(pulse, directScale: 0.8f, echoScale: 0f);

        var result = _sensor.ProcessProbe(mic, loopback, pulse);

        Assert.True(result.SpeakerPulseIgnored);
        Assert.True(result.ReturnAcknowledged);
        Assert.False(result.EchoDetected);
        Assert.Null(result.EchoDelayMs);
        Assert.Null(result.RangeMeters);
        Assert.Equal(mic.Length, result.Residual.Length);
        Assert.All(result.Residual, sample => Assert.Equal(0f, sample));
    }

    [Fact]
    public void ListenRemovesDelayedSpeakerAndKeepsTone()
    {
        int length = Ms(200);
        int delay = Ms(10);
        var loopback = Noise(length, seed: 7);
        var tone = Tone(length, 440);
        var mic = new float[length];
        for (int i = 0; i < length; i++)
        {
            mic[i] = tone[i] * 0.15f;
            if (i >= delay)
                mic[i] += 0.5f * loopback[i - delay];
        }

        var result = _sensor.ProcessListen(mic, loopback);

        Assert.True(result.SpeakerPulseIgnored);
        Assert.True(result.ReturnAcknowledged);
        Assert.Equal(AcousticMode.Listen, result.Mode);
        Assert.True(Normalized(result.Residual, Scale(tone, 0.15f)) > 0.9f);
    }

    [Fact]
    public void ListenKeepsMicWhenSpeakerDoesNotMatch()
    {
        int length = Ms(200);
        var mic = Tone(length, 440);
        var loopback = Tone(length, 2000);

        var result = _sensor.ProcessListen(mic, loopback);

        Assert.False(result.SpeakerPulseIgnored);
        Assert.True(result.ReturnAcknowledged);
        Assert.Equal(mic, result.Residual);
    }

    [Fact]
    public void ListenAcknowledgesSilenceAfterFullSpeakerReject()
    {
        var loopback = Noise(Ms(200), seed: 3);
        var mic = (float[])loopback.Clone();

        var result = _sensor.ProcessListen(mic, loopback);

        Assert.True(result.SpeakerPulseIgnored);
        Assert.True(result.ReturnAcknowledged);
        Assert.Equal(mic.Length, result.Residual.Length);
        Assert.True(Rms(result.Residual) < 1e-4f);
    }

    [Fact]
    public void PlaybackLoopbackLinesUpDirectHitSoEchoStillReturns()
    {
        var pulse = _sensor.CreatePulse();
        int length = Ms(400);
        int direct = Ms(80);
        int echo = direct + Ms(40);
        var mic = new float[length];
        Add(mic, pulse, direct, 0.8f);
        Add(mic, pulse, echo, 0.25f);

        var loopback = _sensor.PlaybackLoopback(mic, pulse);
        var result = _sensor.ProcessProbe(mic, loopback, pulse);

        Assert.True(result.SpeakerPulseIgnored);
        Assert.True(result.ReturnAcknowledged);
        Assert.True(result.EchoDetected);
        Assert.InRange(result.EchoDelayMs!.Value, 39, 41);
        for (int i = 0; i < pulse.Length; i++)
            Assert.Equal(0f, result.Residual[direct + i]);
    }

    [Fact]
    public async Task SessionReturnsScriptedEchoAndListenFrame()
    {
        var pulse = _sensor.CreatePulse();
        var (mic, loopback, _) = Recording(pulse, directScale: 0.8f, echoScale: 0.25f);
        var duplex = new ScriptedDuplex(
            new CapturePair(mic, loopback),
            [new CapturePair((float[])loopback.Clone(), loopback)]);
        var session = new AcousticSession(_sensor, duplex);

        var probe = await session.ProbeAsync();
        Assert.True(probe.EchoDetected);
        Assert.True(probe.ReturnAcknowledged);
        Assert.True(probe.SpeakerPulseIgnored);

        var frames = new List<AcousticReturn>();
        await foreach (var frame in session.ListenAsync())
            frames.Add(frame);

        var listen = Assert.Single(frames);
        Assert.True(listen.SpeakerPulseIgnored);
        Assert.True(listen.ReturnAcknowledged);
        Assert.True(Rms(listen.Residual) < 1e-4f);
    }

    [Fact]
    public void SensitivityOpensTheEchoFloorAndSpeedSetsThePingGap()
    {
        _sensor.EchoSensitivity = 0;
        Assert.InRange(_sensor.EchoMatchFloor, 0.84f, 0.86f);
        _sensor.EchoSensitivity = 1;
        Assert.InRange(_sensor.EchoMatchFloor, 0.20f, 0.22f);
        _sensor.EchoSensitivity = 0.55;
        Assert.InRange(_sensor.EchoMatchFloor, 0.49f, 0.51f);

        Assert.Equal(6, AcousticSensor.PingInterval(0).TotalSeconds, precision: 2);
        Assert.Equal(1.6, AcousticSensor.PingInterval(1).TotalSeconds, precision: 2);
        Assert.Equal(3, AcousticSensor.PingInterval(AcousticSensor.DefaultPingSpeed).TotalSeconds, precision: 3);

        var pulse = _sensor.CreatePulse();
        var (mic, loopback, _) = Recording(pulse, directScale: 0.8f, echoScale: 0.25f);
        _sensor.EchoSensitivity = 0;
        Assert.True(_sensor.ProcessProbe(mic, loopback, pulse).EchoDetected);
        _sensor.EchoSensitivity = 1;
        Assert.True(_sensor.ProcessProbe(mic, loopback, pulse).EchoDetected);
        var (quietMic, quietLoop, _) = Recording(pulse, directScale: 0.8f, echoScale: 0f);
        Assert.False(_sensor.ProcessProbe(quietMic, quietLoop, pulse).EchoDetected);
    }

    private static (float[] Mic, float[] Loopback, int Onset) Recording(float[] pulse, float directScale, float echoScale)
    {
        int length = Ms(250);
        int onset = 1000;
        var loopback = new float[length];
        var mic = new float[length];
        Add(loopback, pulse, onset, 1f);
        Add(mic, pulse, onset + Ms(1), directScale);
        if (echoScale != 0)
            Add(mic, pulse, onset + Ms(40), echoScale);
        return (mic, loopback, onset);
    }

    private static void Add(float[] dest, float[] src, int at, float scale)
    {
        for (int i = 0; i < src.Length && at + i < dest.Length; i++)
            dest[at + i] += src[i] * scale;
    }

    private static float[] Noise(int length, int seed)
    {
        var random = new Random(seed);
        var samples = new float[length];
        for (int i = 0; i < length; i++)
            samples[i] = (float)(random.NextDouble() * 2 - 1);
        return samples;
    }

    private static float[] Tone(int length, double hz)
    {
        var samples = new float[length];
        for (int i = 0; i < length; i++)
            samples[i] = (float)Math.Sin(2 * Math.PI * hz * i / AcousticSensor.SampleRate);
        return samples;
    }

    private static float[] Scale(float[] samples, float scale)
    {
        var output = new float[samples.Length];
        for (int i = 0; i < samples.Length; i++)
            output[i] = samples[i] * scale;
        return output;
    }

    private static float Normalized(float[] left, float[] right)
    {
        double dot = 0;
        double leftEnergy = 0;
        double rightEnergy = 0;
        int count = Math.Min(left.Length, right.Length);
        for (int i = 0; i < count; i++)
        {
            dot += left[i] * right[i];
            leftEnergy += left[i] * left[i];
            rightEnergy += right[i] * right[i];
        }

        return (float)(dot / Math.Sqrt(leftEnergy * rightEnergy));
    }

    private static float Rms(float[] samples)
    {
        double sum = 0;
        for (int i = 0; i < samples.Length; i++)
            sum += (double)samples[i] * samples[i];
        return (float)Math.Sqrt(sum / samples.Length);
    }

    private static double Dbfs(float peak) => 20 * Math.Log10(peak);

    private static int Ms(int ms) => AcousticSensor.SampleRate * ms / 1000;

    private sealed class ScriptedDuplex : IAcousticDuplex
    {
        private readonly CapturePair _probe;
        private readonly IReadOnlyList<CapturePair> _listen;

        public ScriptedDuplex(CapturePair probe, IReadOnlyList<CapturePair> listen)
        {
            _probe = probe;
            _listen = listen;
        }

        public Task<CapturePair> ProbeAsync(ReadOnlyMemory<float> pulse, int recordSamples, CancellationToken cancellationToken)
            => Task.FromResult(_probe);

        public async IAsyncEnumerable<CapturePair> ListenAsync(
            int frameSamples,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            foreach (var frame in _listen)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return frame;
                await Task.Yield();
            }
        }
    }
}

public class LocalAreaTextTests
{
    [Fact]
    public void PlaceWeatherAndEventsReadTheLocalArea()
    {
        var place = LocalAreaText.Place(
            """{"success":true,"city":"Chicago","region":"Illinois","latitude":41.88,"longitude":-87.63}""");
        Assert.NotNull(place);
        Assert.Equal("Chicago, Illinois", place.Value.Name);
        Assert.Equal(41.88, place.Value.Latitude, precision: 2);

        Assert.Equal(
            "42°F  cloudy  wind 9 mph",
            LocalAreaText.Weather(
                """{"current":{"temperature_2m":41.6,"weather_code":2,"wind_speed_10m":9.2}}"""));
        Assert.Equal(
            "Wind Advisory",
            LocalAreaText.Events(
                """{"features":[{"properties":{"event":"Wind Advisory","headline":"Wind Advisory issued"}}]}"""));
        Assert.Equal(
            "No listed events for this area",
            LocalAreaText.Events("""{"features":[]}"""));
        Assert.Contains("latitude=41.88", LocalAreaText.ForecastUrl(41.88, -87.63));
    }
}
