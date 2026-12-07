using System.Runtime.InteropServices;
using Shadow.Acoustic;

namespace Shadow.Pulse;

/// <summary>
/// Mic and speaker through ALSA when PulseAudio is not running.
/// </summary>
public sealed class AlsaDuplex : IAcousticDuplex
{
    private const int Playback = 0;
    private const int Capture = 1;
    private const int Float32Le = 14;
    private const int Interleaved = 3;

    private static string _capture = "default";
    private static string _playback = "default";

    /// <summary>
    /// A USB microphone is the capture path on boards whose built-in codec can only play.
    /// </summary>
    public static bool PreferUsbCapture()
    {
        var capture = FirstCapture(usbOnly: true);
        if (capture == null)
            return false;

        _capture = capture;
        _playback = FirstPlayback(except: capture) ?? "default";
        Console.Error.WriteLine($"Audio: USB mic {_capture}, speaker {_playback}");
        return true;
    }

    public static bool Available()
    {
        if (CanOpen(Capture, _capture) && _capture != "default")
            return true;

        var capture = FirstCapture(usbOnly: false);
        if (capture == null)
            return false;

        _capture = capture;
        _playback = FirstPlayback(except: capture) ?? FirstPlayback(except: null) ?? "default";
        Console.Error.WriteLine($"Audio: mic {_capture}, speaker {_playback}");
        return true;
    }

    public async Task<CapturePair> ProbeAsync(
        ReadOnlyMemory<float> pulse,
        int recordSamples,
        CancellationToken cancellationToken)
    {
        var pulseCopy = pulse.ToArray();
        var mic = Open(Capture, _capture);
        var player = Open(Playback, _playback);
        var micSamples = new SampleBuffer();
        using var stop = new CancellationTokenSource();
        var read = Task.Run(() => ReadLoop(mic, micSamples, stop.Token), CancellationToken.None);

        try
        {
            await Task.Delay(40, cancellationToken);
            int micMark = micSamples.Count;
            var played = new float[pulseCopy.Length + AcousticSensor.SampleRate / 5];
            pulseCopy.CopyTo(played, 0);
            Write(player, played);
            await Task.Delay(TimeSpan.FromSeconds(recordSamples / (double)AcousticSensor.SampleRate), cancellationToken);
            stop.Cancel();
            await read;
            var micBuffer = micSamples.Slice(micMark, recordSamples);
            var loopback = new AcousticSensor().PlaybackLoopback(micBuffer, pulseCopy);
            return new CapturePair(micBuffer, loopback);
        }
        finally
        {
            stop.Cancel();
            Close(player);
            Close(mic);
        }
    }

    public async IAsyncEnumerable<CapturePair> ListenAsync(
        int frameSamples,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var mic = Open(Capture, _capture);
        var micSamples = new SampleBuffer();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var read = Task.Run(() => ReadLoop(mic, micSamples, stop.Token), CancellationToken.None);

        try
        {
            int micCursor = 0;
            while (!cancellationToken.IsCancellationRequested)
            {
                await WaitFor(micSamples, micCursor + frameSamples, cancellationToken);
                var micFrame = micSamples.Slice(micCursor, frameSamples);
                yield return new CapturePair(micFrame, new float[frameSamples]);
                micCursor += frameSamples;
            }
        }
        finally
        {
            stop.Cancel();
            try
            {
                await read;
            }
            catch (Exception)
            {
            }

            Close(mic);
        }
    }

    private static void ReadLoop(IntPtr stream, SampleBuffer target, CancellationToken cancellationToken)
    {
        var bytes = new byte[AcousticSensor.SampleRate / 100 * 4];
        var frames = (ulong)(bytes.Length / 4);
        var floats = new float[frames];
        while (!cancellationToken.IsCancellationRequested)
        {
            long read = PcmRead(stream, bytes, frames);
            if (read < 0)
            {
                if (PcmRecover(stream, (int)read, 1) < 0)
                    break;
                continue;
            }

            if (read == 0)
                continue;

            Buffer.BlockCopy(bytes, 0, floats, 0, (int)read * 4);
            var block = new float[read];
            Array.Copy(floats, block, read);
            target.Add(block);
        }
    }

    private static async Task WaitFor(SampleBuffer buffer, int count, CancellationToken cancellationToken)
    {
        while (buffer.Count < count)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(10, cancellationToken);
        }
    }

    private static void Write(IntPtr stream, float[] samples)
    {
        int offset = 0;
        while (offset < samples.Length)
        {
            var slice = samples.AsSpan(offset).ToArray();
            var bytes = new byte[slice.Length * 4];
            Buffer.BlockCopy(slice, 0, bytes, 0, bytes.Length);
            long written = PcmWrite(stream, bytes, (ulong)slice.Length);
            if (written < 0)
            {
                if (PcmRecover(stream, (int)written, 1) < 0)
                    throw new InvalidOperationException($"Speaker write failed ({Error((int)written)}).");
                continue;
            }

            offset += (int)written;
        }
    }

    private readonly record struct SoundCard(int Index, bool Usb);

    private static string? FirstCapture(bool usbOnly)
    {
        foreach (var card in ReadCards())
        {
            if (usbOnly && !card.Usb)
                continue;
            var name = $"plughw:{card.Index},0";
            if (CanOpen(Capture, name))
                return name;
        }

        if (usbOnly)
            return null;

        foreach (var name in new[] { "default", "sysdefault" })
        {
            if (CanOpen(Capture, name))
                return name;
        }

        return null;
    }

    private static string? FirstPlayback(string? except)
    {
        foreach (var card in ReadCards())
        {
            var name = $"plughw:{card.Index},0";
            if (name == except || card.Usb)
                continue;
            if (CanOpen(Playback, name))
                return name;
        }

        foreach (var name in new[] { "default", "sysdefault" })
        {
            if (name != except && CanOpen(Playback, name))
                return name;
        }

        return null;
    }

    private static bool CanOpen(int stream, string device)
    {
        try
        {
            Close(Open(stream, device));
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static IEnumerable<SoundCard> ReadCards()
    {
        var path = "/proc/asound/cards";
        if (!File.Exists(path))
        {
            for (var index = 0; index < 6; index++)
                yield return new SoundCard(index, index > 0);
            yield break;
        }

        foreach (var line in File.ReadAllLines(path))
        {
            var trimmed = line.TrimStart();
            if (trimmed.Length == 0 || !char.IsDigit(trimmed[0]))
                continue;

            var end = 1;
            while (end < trimmed.Length && char.IsDigit(trimmed[end]))
                end++;
            if (!int.TryParse(trimmed[..end], out var index))
                continue;

            yield return new SoundCard(index, line.Contains("USB", StringComparison.OrdinalIgnoreCase));
        }
    }

    private static IntPtr Open(int stream, string device)
    {
        int code = PcmOpen(out var pcm, device, stream, 0);
        if (code < 0)
            throw new InvalidOperationException($"Could not open audio ({Error(code)}).");

        code = PcmSetParams(pcm, Float32Le, Interleaved, 1, (uint)AcousticSensor.SampleRate, 1, 200_000);
        if (code < 0)
        {
            PcmClose(pcm);
            throw new InvalidOperationException($"Could not set audio format ({Error(code)}).");
        }

        return pcm;
    }

    private static void Close(IntPtr pcm)
    {
        if (pcm != IntPtr.Zero)
            PcmClose(pcm);
    }

    private static string Error(int code)
    {
        var pointer = PcmStrError(code);
        return pointer == IntPtr.Zero ? code.ToString() : Marshal.PtrToStringUTF8(pointer) ?? code.ToString();
    }

    [DllImport("libasound.so.2", EntryPoint = "snd_pcm_open")]
    private static extern int PcmOpen(out IntPtr pcm, string name, int stream, int mode);

    [DllImport("libasound.so.2", EntryPoint = "snd_pcm_set_params")]
    private static extern int PcmSetParams(IntPtr pcm, int format, int access, uint channels, uint rate, int softResample, uint latency);

    [DllImport("libasound.so.2", EntryPoint = "snd_pcm_readi")]
    private static extern long PcmRead(IntPtr pcm, byte[] buffer, ulong frames);

    [DllImport("libasound.so.2", EntryPoint = "snd_pcm_writei")]
    private static extern long PcmWrite(IntPtr pcm, byte[] buffer, ulong frames);

    [DllImport("libasound.so.2", EntryPoint = "snd_pcm_recover")]
    private static extern int PcmRecover(IntPtr pcm, int error, int silent);

    [DllImport("libasound.so.2", EntryPoint = "snd_pcm_close")]
    private static extern int PcmClose(IntPtr pcm);

    [DllImport("libasound.so.2", EntryPoint = "snd_strerror")]
    private static extern IntPtr PcmStrError(int error);

    private sealed class SampleBuffer
    {
        private readonly object _gate = new();
        private readonly List<float> _samples = [];

        public int Count
        {
            get
            {
                lock (_gate)
                    return _samples.Count;
            }
        }

        public void Add(float[] block)
        {
            lock (_gate)
                _samples.AddRange(block);
        }

        public float[] Slice(int start, int length)
        {
            lock (_gate)
            {
                var output = new float[length];
                int available = Math.Max(0, _samples.Count - start);
                int count = Math.Min(length, available);
                for (int i = 0; i < count; i++)
                    output[i] = _samples[start + i];
                return output;
            }
        }
    }
}
