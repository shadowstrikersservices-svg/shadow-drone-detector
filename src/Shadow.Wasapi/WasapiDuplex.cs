using System.Diagnostics;
using System.Runtime.Versioning;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Shadow.Acoustic;

namespace Shadow.Wasapi;

[SupportedOSPlatform("windows")]
public sealed class WasapiDuplex : IAcousticDuplex
{
    public async Task<CapturePair> ProbeAsync(
        ReadOnlyMemory<float> pulse,
        int recordSamples,
        CancellationToken cancellationToken)
    {
        var pulseCopy = pulse.ToArray();
        using var micCap = new WasapiCapture();
        using var loopCap = new WasapiLoopbackCapture();
        var mic = new TimedMonoBuffer();
        var loop = new TimedMonoBuffer();
        Attach(micCap, mic);
        Attach(loopCap, loop);
        micCap.StartRecording();
        loopCap.StartRecording();
        PulseOutput? output = null;
        try
        {
            await WaitUntilReady(mic, loop, cancellationToken);
            long playTicks = Stopwatch.GetTimestamp();
            output = StartPulse(pulseCopy, loopCap.WaveFormat);
            long endTicks = playTicks + TicksForSamples(recordSamples);
            await WaitUntilCovered(mic, loop, endTicks, cancellationToken);

            return new CapturePair(
                To48k(mic, playTicks, endTicks, recordSamples),
                To48k(loop, playTicks, endTicks, recordSamples));
        }
        finally
        {
            Stop(output);
            Stop(micCap);
            Stop(loopCap);
        }
    }

    public async IAsyncEnumerable<CapturePair> ListenAsync(
        int frameSamples,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var micCap = new WasapiCapture();
        using var loopCap = new WasapiLoopbackCapture();
        var mic = new TimedMonoBuffer();
        var loop = new TimedMonoBuffer();
        Attach(micCap, mic);
        Attach(loopCap, loop);
        micCap.StartRecording();
        loopCap.StartRecording();
        try
        {
            await WaitUntilReady(mic, loop, cancellationToken);
            long windowStart = Stopwatch.GetTimestamp();
            long frameTicks = TicksForSamples(frameSamples);
            while (!cancellationToken.IsCancellationRequested)
            {
                long windowEnd = windowStart + frameTicks;
                await WaitUntilCovered(mic, loop, windowEnd, cancellationToken);
                yield return new CapturePair(
                    To48k(mic, windowStart, windowEnd, frameSamples),
                    To48k(loop, windowStart, windowEnd, frameSamples));
                windowStart = windowEnd;
            }
        }
        finally
        {
            Stop(micCap);
            Stop(loopCap);
        }
    }

    private static void Attach(WasapiCapture capture, TimedMonoBuffer buffer)
    {
        capture.DataAvailable += (_, args) =>
        {
            var mono = AudioConvert.ToMono(args.Buffer, args.BytesRecorded, capture.WaveFormat);
            buffer.Append(mono, capture.WaveFormat.SampleRate);
        };
    }

    private static float[] To48k(TimedMonoBuffer buffer, long startTicks, long endTicks, int length)
    {
        var native = buffer.Slice(startTicks, endTicks, out int rate);
        if (native.Length == 0 || rate <= 0)
            return new float[length];

        return AudioConvert.Fit(AudioConvert.Resample(native, rate, AcousticSensor.SampleRate), length);
    }

    private static PulseOutput StartPulse(float[] pulse48k, WaveFormat deviceFormat)
    {
        var played = AudioConvert.Resample(pulse48k, AcousticSensor.SampleRate, deviceFormat.SampleRate);
        int pad = Math.Max(1, deviceFormat.SampleRate / 5);
        var padded = new float[played.Length + pad];
        played.CopyTo(padded, 0);
        var bytes = AudioConvert.FromMono(padded, deviceFormat);
        var stream = new MemoryStream(bytes);
        var source = new RawSourceWaveStream(stream, deviceFormat);
        var output = new WasapiOut();
        output.Init(source);
        output.Volume = 1f;
        var previousLevel = RaiseEndpointVolume();
        output.Play();
        return new PulseOutput(output, source, stream, previousLevel);
    }

    private static float? RaiseEndpointVolume()
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            var volume = device.AudioEndpointVolume;
            float previous = volume.MasterVolumeLevelScalar;
            volume.Mute = false;
            volume.MasterVolumeLevelScalar = 1f;
            return previous;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static void RestoreEndpointVolume(float level)
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            device.AudioEndpointVolume.MasterVolumeLevelScalar = Math.Clamp(level, 0f, 1f);
        }
        catch (Exception)
        {
        }
    }

    private static async Task WaitUntilReady(TimedMonoBuffer mic, TimedMonoBuffer loop, CancellationToken cancellationToken)
    {
        long deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency;
        while (!mic.HasAudio || !loop.HasAudio)
        {
            if (Stopwatch.GetTimestamp() > deadline)
                throw new InvalidOperationException("Microphone or speaker loopback did not start.");

            await Task.Delay(10, cancellationToken);
        }
    }

    private static async Task WaitUntilCovered(
        TimedMonoBuffer mic,
        TimedMonoBuffer loop,
        long endTicks,
        CancellationToken cancellationToken)
    {
        long deadline = endTicks + Stopwatch.Frequency / 2;
        while (!mic.Covers(endTicks) || !loop.Covers(endTicks))
        {
            if (Stopwatch.GetTimestamp() > deadline)
                return;

            var remaining = endTicks - Stopwatch.GetTimestamp();
            int delay = remaining > 0
                ? (int)Math.Clamp(remaining * 1000 / Stopwatch.Frequency, 5, 50)
                : 5;
            await Task.Delay(delay, cancellationToken);
        }
    }

    private static long TicksForSamples(int samplesAt48k)
    {
        return (long)(Stopwatch.Frequency * (samplesAt48k / (double)AcousticSensor.SampleRate));
    }

    private static void Stop(WasapiCapture? capture)
    {
        if (capture == null)
            return;

        try
        {
            capture.StopRecording();
        }
        catch (Exception)
        {
        }
    }

    private static void Stop(PulseOutput? output) => output?.Dispose();

    private sealed class PulseOutput : IDisposable
    {
        private readonly WasapiOut _output;
        private readonly RawSourceWaveStream _source;
        private readonly MemoryStream _stream;
        private readonly float? _previousLevel;

        public PulseOutput(WasapiOut output, RawSourceWaveStream source, MemoryStream stream, float? previousLevel)
        {
            _output = output;
            _source = source;
            _stream = stream;
            _previousLevel = previousLevel;
        }

        public void Dispose()
        {
            try
            {
                _output.Stop();
            }
            catch (Exception)
            {
            }

            _output.Dispose();
            _source.Dispose();
            _stream.Dispose();
            if (_previousLevel is float level)
                RestoreEndpointVolume(level);
        }
    }
}
