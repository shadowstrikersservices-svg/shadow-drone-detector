using System.Diagnostics;
using System.Runtime.Versioning;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Shadow.Acoustic;

namespace Shadow.Wasapi;

/// <summary>
/// Desktop listen/probe session on the next radar app.
/// Windows sends no speaker loopback until the render endpoint is playing, so the
/// speaker opens first and stays open. Probe mixes the chirp into that stream.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WasapiDuplex : IAcousticDuplex
{
    public async Task<CapturePair> ProbeAsync(
        ReadOnlyMemory<float> pulse,
        int recordSamples,
        CancellationToken cancellationToken)
    {
        var pulseCopy = pulse.ToArray();
        using var devices = new MMDeviceEnumerator();
        using var renderDevice = devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        using var micCap = new WasapiCapture();
        using var loopCap = new WasapiLoopbackCapture(renderDevice);
        using var speaker = new SpeakerMix(renderDevice.ID, loopCap.WaveFormat);
        var mic = new TimedMonoBuffer();
        var loop = new TimedMonoBuffer();
        Attach(micCap, mic);
        Attach(loopCap, loop);
        micCap.StartRecording();
        loopCap.StartRecording();
        float? previousLevel = null;
        try
        {
            await WaitForMic(mic, cancellationToken);
            await GiveLoopbackAMoment(loop, cancellationToken);
            previousLevel = RaiseEndpointVolume();
            long playTicks = Stopwatch.GetTimestamp();
            speaker.Enqueue(pulseCopy);
            long endTicks = playTicks + TicksForSamples(recordSamples);
            await WaitUntilCovered(mic, loop, endTicks, cancellationToken);

            var micBuffer = To48k(mic, playTicks, endTicks, recordSamples);
            var loopBuffer = To48k(loop, playTicks, endTicks, recordSamples);
            if (Peak(loopBuffer) <= 1e-4f)
                loopBuffer = new AcousticSensor().PlaybackLoopback(micBuffer, pulseCopy);

            return new CapturePair(micBuffer, loopBuffer);
        }
        finally
        {
            if (previousLevel is float level)
                RestoreEndpointVolume(level);

            Stop(micCap);
            Stop(loopCap);
        }
    }

    public async IAsyncEnumerable<CapturePair> ListenAsync(
        int frameSamples,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var devices = new MMDeviceEnumerator();
        using var renderDevice = devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        using var micCap = new WasapiCapture();
        using var loopCap = new WasapiLoopbackCapture(renderDevice);
        using var speaker = new SpeakerMix(renderDevice.ID, loopCap.WaveFormat);
        var mic = new TimedMonoBuffer();
        var loop = new TimedMonoBuffer();
        Attach(micCap, mic);
        Attach(loopCap, loop);
        micCap.StartRecording();
        loopCap.StartRecording();
        try
        {
            await WaitForMic(mic, cancellationToken);
            await GiveLoopbackAMoment(loop, cancellationToken);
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

    private static float Peak(ReadOnlySpan<float> samples)
    {
        float peak = 0f;
        foreach (float sample in samples)
        {
            float magnitude = Math.Abs(sample);
            if (magnitude > peak)
                peak = magnitude;
        }

        return peak;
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

    private static async Task WaitForMic(TimedMonoBuffer mic, CancellationToken cancellationToken)
    {
        long deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency;
        while (!mic.HasAudio)
        {
            if (Stopwatch.GetTimestamp() > deadline)
                throw new InvalidOperationException("Microphone did not start.");

            await Task.Delay(10, cancellationToken);
        }
    }

    private static async Task GiveLoopbackAMoment(TimedMonoBuffer loop, CancellationToken cancellationToken)
    {
        long deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 2;
        while (!loop.HasAudio && Stopwatch.GetTimestamp() < deadline)
            await Task.Delay(10, cancellationToken);
    }

    private static async Task WaitUntilCovered(
        TimedMonoBuffer mic,
        TimedMonoBuffer loop,
        long endTicks,
        CancellationToken cancellationToken)
    {
        long deadline = endTicks + Stopwatch.Frequency / 2;
        while (!mic.Covers(endTicks) || (loop.HasAudio && !loop.Covers(endTicks)))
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

    /// <summary>
    /// One render stream for the desktop session. Silence keeps loopback alive.
    /// The probe chirp is mixed into the same stream so it is what the speakers play.
    /// </summary>
    private sealed class SpeakerMix : IDisposable
    {
        private readonly WaveFormat _format;
        private readonly BufferedWaveProvider _buffer;
        private readonly Thread _thread;
        private readonly ManualResetEventSlim _ready = new(false);
        private readonly object _gate = new();
        private WasapiOut? _output;
        private Exception? _startError;
        private volatile bool _run = true;

        public SpeakerMix(string deviceId, WaveFormat format)
        {
            _format = format;
            _buffer = new BufferedWaveProvider(format)
            {
                BufferDuration = TimeSpan.FromSeconds(4),
                DiscardOnBufferOverflow = true
            };
            WriteSilence(_format.AverageBytesPerSecond / 8);
            _thread = new Thread(() => Run(deviceId))
            {
                IsBackground = true,
                Name = "shadow-speaker"
            };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
            if (!_ready.Wait(TimeSpan.FromSeconds(3)) || _startError != null)
            {
                Dispose();
                throw new InvalidOperationException(
                    _startError == null
                        ? "Speaker did not start."
                        : $"Speaker did not start. {_startError.Message}",
                    _startError);
            }
        }

        public void Enqueue(ReadOnlySpan<float> mono48k)
        {
            if (mono48k.Length == 0)
                return;

            var played = AudioConvert.Resample(mono48k, AcousticSensor.SampleRate, _format.SampleRate);
            var bytes = AudioConvert.FromMono(played, _format);
            lock (_gate)
                _buffer.AddSamples(bytes, 0, bytes.Length);
        }

        public void Dispose()
        {
            _run = false;
            try
            {
                _ready.Set();
            }
            catch (ObjectDisposedException)
            {
            }

            if (_thread.IsAlive)
                _thread.Join(TimeSpan.FromSeconds(2));
        }

        private void Run(string deviceId)
        {
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                using var device = enumerator.GetDevice(deviceId);
                _output = new WasapiOut(device, AudioClientShareMode.Shared, true, 30);
                _output.Init(_buffer);
                _output.Volume = 1f;
                _output.Play();
                _ready.Set();
                while (_run)
                {
                    lock (_gate)
                    {
                        if (_buffer.BufferedDuration < TimeSpan.FromMilliseconds(120))
                            WriteSilence(_format.AverageBytesPerSecond / 20);
                    }

                    Thread.Sleep(15);
                }

                _output.Stop();
            }
            catch (Exception ex)
            {
                _startError = ex;
                _ready.Set();
            }
            finally
            {
                _output?.Dispose();
                _output = null;
            }
        }

        private void WriteSilence(int bytes)
        {
            int align = Math.Max(1, _format.BlockAlign);
            bytes -= bytes % align;
            if (bytes <= 0)
                return;

            _buffer.AddSamples(new byte[bytes], 0, bytes);
        }
    }
}
