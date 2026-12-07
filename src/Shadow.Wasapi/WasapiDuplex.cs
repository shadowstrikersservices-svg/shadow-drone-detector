using System.Diagnostics;
using System.Runtime.Versioning;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Shadow.Acoustic;

namespace Shadow.Wasapi;

/// <summary>
/// Aux speaker cord and the separate mic-jack earphone, opened shared so other
/// drone tools can use the same jacks. The speaker stays playing so loopback
/// has something to capture, and a busy jack does not close the radar.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WasapiDuplex : IAcousticDuplex
{
    public string RouteLabel { get; private set; } = "AUX speaker and mic jack, shared with other tools";

    public string? LastError { get; private set; }

    public async Task<CapturePair> ProbeAsync(
        ReadOnlyMemory<float> pulse,
        int recordSamples,
        CancellationToken cancellationToken)
    {
        var pulseCopy = pulse.ToArray();
        JackSession? jack = null;
        try
        {
            jack = JackSession.Open(this);
            LastError = null;
            var mic = jack.Mic;
            var loop = jack.Loop;
            Attach(jack.MicCapture, mic);
            if (jack.LoopCapture != null)
                Attach(jack.LoopCapture, loop);
            jack.MicCapture.StartRecording();
            jack.LoopCapture?.StartRecording();
            await WaitForMic(mic, cancellationToken);
            if (jack.LoopCapture != null)
                await GiveLoopbackAMoment(loop, cancellationToken);

            long playTicks = Stopwatch.GetTimestamp();
            jack.Speaker?.Enqueue(pulseCopy);
            long endTicks = playTicks + TicksForSamples(recordSamples);
            await WaitUntilCovered(mic, loop, endTicks, cancellationToken);

            var micBuffer = To48k(mic, playTicks, endTicks, recordSamples);
            var loopBuffer = To48k(loop, playTicks, endTicks, recordSamples);
            if (Peak(loopBuffer) <= 1e-4f)
                loopBuffer = new AcousticSensor().PlaybackLoopback(micBuffer, pulseCopy);
            return new CapturePair(micBuffer, loopBuffer);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            LastError = ShareMessage(ex);
            var quiet = new float[recordSamples];
            return new CapturePair(quiet, new AcousticSensor().PlaybackLoopback(quiet, pulseCopy));
        }
        finally
        {
            jack?.Dispose();
        }
    }

    public async IAsyncEnumerable<CapturePair> ListenAsync(
        int frameSamples,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            JackSession? jack = null;
            string? blocked = null;
            try
            {
                jack = JackSession.Open(this);
                LastError = null;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                blocked = ShareMessage(ex);
            }

            if (blocked != null)
            {
                LastError = blocked;
                yield return new CapturePair(new float[frameSamples], new float[frameSamples]);
                try
                {
                    await Task.Delay(800, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    yield break;
                }

                continue;
            }

            var mic = jack!.Mic;
            var loop = jack.Loop;
            Attach(jack.MicCapture, mic);
            if (jack.LoopCapture != null)
                Attach(jack.LoopCapture, loop);
            try
            {
                jack.MicCapture.StartRecording();
                jack.LoopCapture?.StartRecording();
                await WaitForMic(mic, cancellationToken);
                if (jack.LoopCapture != null)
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
                jack.Dispose();
            }
        }
    }

    private static string ShareMessage(Exception ex)
    {
        return "AUX speaker and mic jack stayed shared. " + ex.Message + " Other testing apps can keep the cord. Trying again.";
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

    private static async Task WaitForMic(TimedMonoBuffer mic, CancellationToken cancellationToken)
    {
        long deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency;
        while (!mic.HasAudio)
        {
            if (Stopwatch.GetTimestamp() > deadline)
                throw new InvalidOperationException("Mic jack did not start.");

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

    private static MMDevice Pick(MMDeviceEnumerator devices, DataFlow flow)
    {
        MMDevice? best = null;
        int bestScore = int.MinValue;
        foreach (var device in devices.EnumerateAudioEndPoints(flow, DeviceState.Active))
        {
            int score = Score(device, flow);
            if (score > bestScore)
            {
                best?.Dispose();
                best = device;
                bestScore = score;
            }
            else
            {
                device.Dispose();
            }
        }

        if (best != null && bestScore > 0)
            return best;

        best?.Dispose();
        return devices.GetDefaultAudioEndpoint(flow, Role.Multimedia);
    }

    private static int Score(MMDevice device, DataFlow flow)
    {
        string name;
        try
        {
            name = (device.FriendlyName + " " + device.DeviceFriendlyName).ToLowerInvariant();
        }
        catch (Exception)
        {
            return -100;
        }

        if (name.Contains("hdmi") || name.Contains("displayport") || name.Contains("nvidia") || name.Contains("digital output") || name.Contains("spdif") || name.Contains("steam streaming"))
            return -50;
        if (name.Contains("stereo mix") || name.Contains("loopback") || name.Contains("what u hear") || name.Contains("cable output") || name.Contains("vb-audio") || name.Contains("virtual"))
            return -40;

        int form = FormFactor(device);
        int score = 1;
        if (flow == DataFlow.Render)
        {
            if (form == 3)
                score += 50;
            if (form == 1)
                score += 40;
            if (name.Contains("headphone") || name.Contains("headset") || name.Contains("aux") || name.Contains("speaker") || name.Contains("realtek") || name.Contains("jack") || name.Contains("line out"))
                score += 30;
            if (name.Contains("bluetooth"))
                score -= 20;
            return score;
        }

        if (form == 4)
            score += 50;
        if (form == 5)
            score += 15;
        if (name.Contains("microphone") || name.Contains("mic in") || name.Contains("mic jack") || name.Contains("rear mic") || name.Contains("front mic") || name.Contains("line in") || name.Contains("earphone"))
            score += 30;
        if (name.Contains("hands-free") || name.Contains("bluetooth"))
            score -= 15;
        return score;
    }

    // Windows endpoint form factor: 1 speakers, 3 headphones, 4 microphone, 5 headset.
    private static int FormFactor(MMDevice device)
    {
        try
        {
            if (!device.Properties.Contains(PropertyKeys.PKEY_AudioEndpoint_FormFactor))
                return -1;
            return Convert.ToInt32(device.Properties[PropertyKeys.PKEY_AudioEndpoint_FormFactor].Value);
        }
        catch (Exception)
        {
            return -1;
        }
    }

    private static string SafeName(MMDevice device)
    {
        try
        {
            return device.FriendlyName;
        }
        catch (Exception)
        {
            return "jack";
        }
    }

    private sealed class JackSession : IDisposable
    {
        private readonly MMDeviceEnumerator _devices;
        private readonly MMDevice _render;
        private readonly MMDevice _capture;

        public WasapiCapture MicCapture { get; }
        public WasapiLoopbackCapture? LoopCapture { get; }
        public SpeakerMix? Speaker { get; }
        public TimedMonoBuffer Mic { get; } = new();
        public TimedMonoBuffer Loop { get; } = new();

        private JackSession(
            MMDeviceEnumerator devices,
            MMDevice render,
            MMDevice capture,
            WasapiCapture micCapture,
            WasapiLoopbackCapture? loopCapture,
            SpeakerMix? speaker)
        {
            _devices = devices;
            _render = render;
            _capture = capture;
            MicCapture = micCapture;
            LoopCapture = loopCapture;
            Speaker = speaker;
        }

        public static JackSession Open(WasapiDuplex owner)
        {
            var devices = new MMDeviceEnumerator();
            var render = Pick(devices, DataFlow.Render);
            var capture = Pick(devices, DataFlow.Capture);
            owner.RouteLabel = $"AUX speaker  {SafeName(render)}    mic jack  {SafeName(capture)}    shared";
            WasapiCapture? micCapture = null;
            WasapiLoopbackCapture? loopCapture = null;
            SpeakerMix? speaker = null;
            try
            {
                micCapture = new WasapiCapture(capture, false, 100);
                try
                {
                    loopCapture = new WasapiLoopbackCapture(render);
                    speaker = new SpeakerMix(render.ID, loopCapture.WaveFormat);
                }
                catch (Exception)
                {
                    loopCapture?.Dispose();
                    loopCapture = null;
                    speaker?.Dispose();
                    speaker = null;
                }

                return new JackSession(devices, render, capture, micCapture, loopCapture, speaker);
            }
            catch
            {
                speaker?.Dispose();
                loopCapture?.Dispose();
                micCapture?.Dispose();
                render.Dispose();
                capture.Dispose();
                devices.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            try
            {
                MicCapture.StopRecording();
            }
            catch (Exception)
            {
            }

            try
            {
                LoopCapture?.StopRecording();
            }
            catch (Exception)
            {
            }

            Speaker?.Dispose();
            MicCapture.Dispose();
            LoopCapture?.Dispose();
            _render.Dispose();
            _capture.Dispose();
            _devices.Dispose();
        }
    }

    /// <summary>
    /// Shared render stream on the aux speaker. Silence keeps loopback alive.
    /// The probe chirp is mixed into that same stream.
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
                        ? "AUX speaker did not start."
                        : $"AUX speaker did not start. {_startError.Message}",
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
                _output = new WasapiOut(device, AudioClientShareMode.Shared, false, 100);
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
