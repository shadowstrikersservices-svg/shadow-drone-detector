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

    private static string _device = "default";

    public static bool Available()
    {
        foreach (var name in new[] { "default", "sysdefault", "plughw:0,0", "hw:0,0" })
        {
            try
            {
                var handle = Open(Capture, name);
                Close(handle);
                _device = name;
                return true;
            }
            catch (Exception)
            {
            }
        }

        return false;
    }

    public async Task<CapturePair> ProbeAsync(
        ReadOnlyMemory<float> pulse,
        int recordSamples,
        CancellationToken cancellationToken)
    {
        var pulseCopy = pulse.ToArray();
        var mic = Open(Capture, _device);
        var player = Open(Playback, _device);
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
        var mic = Open(Capture, _device);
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
