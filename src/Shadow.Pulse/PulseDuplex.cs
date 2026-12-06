using System.Runtime.InteropServices;
using Shadow.Acoustic;

namespace Shadow.Pulse;

/// <summary>
/// Mic and speaker capture through PulseAudio or PipeWire's Pulse compatibility library.
/// The Linux app needs libpulse-simple.so.0 at runtime.
/// </summary>
public sealed class PulseDuplex : IAcousticDuplex
{
    private const int Playback = 1;
    private const int Record = 2;
    private const int Float32Le = 5;
    private const string MonitorDevice = "@DEFAULT_MONITOR@";

    public async Task<CapturePair> ProbeAsync(
        ReadOnlyMemory<float> pulse,
        int recordSamples,
        CancellationToken cancellationToken)
    {
        var pulseCopy = pulse.ToArray();
        var spec = Spec();
        var mic = Open(Record, null, ref spec, "shadow-detector-mic");
        var monitor = TryOpen(Record, MonitorDevice, ref spec, "shadow-detector-monitor");
        var player = Open(Playback, null, ref spec, "shadow-detector-probe");
        var micSamples = new SampleBuffer();
        var monitorSamples = new SampleBuffer();
        using var stop = new CancellationTokenSource();
        var reads = new List<Task>
        {
            Task.Run(() => ReadLoop(mic, micSamples, stop.Token), CancellationToken.None)
        };
        if (monitor != IntPtr.Zero)
            reads.Add(Task.Run(() => ReadLoop(monitor, monitorSamples, stop.Token), CancellationToken.None));

        try
        {
            await Task.Delay(40, cancellationToken);
            int micMark = micSamples.Count;
            int monitorMark = monitorSamples.Count;
            var played = new float[pulseCopy.Length + AcousticSensor.SampleRate / 5];
            pulseCopy.CopyTo(played, 0);
            Write(player, played);
            await Task.Delay(TimeSpan.FromSeconds(recordSamples / (double)AcousticSensor.SampleRate), cancellationToken);
            stop.Cancel();
            await Task.WhenAll(reads);

            var micBuffer = micSamples.Slice(micMark, recordSamples);
            float[] loopback = monitor != IntPtr.Zero
                ? monitorSamples.Slice(monitorMark, recordSamples)
                : new AcousticSensor().PlaybackLoopback(micBuffer, pulseCopy);
            return new CapturePair(micBuffer, loopback);
        }
        finally
        {
            stop.Cancel();
            Free(player);
            Free(mic);
            Free(monitor);
        }
    }

    public async IAsyncEnumerable<CapturePair> ListenAsync(
        int frameSamples,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var spec = Spec();
        var mic = Open(Record, null, ref spec, "shadow-detector-mic");
        var monitor = TryOpen(Record, MonitorDevice, ref spec, "shadow-detector-monitor");
        var micSamples = new SampleBuffer();
        var monitorSamples = new SampleBuffer();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var reads = new List<Task>
        {
            Task.Run(() => ReadLoop(mic, micSamples, stop.Token), CancellationToken.None)
        };
        if (monitor != IntPtr.Zero)
            reads.Add(Task.Run(() => ReadLoop(monitor, monitorSamples, stop.Token), CancellationToken.None));

        try
        {
            int micCursor = 0;
            int monitorCursor = 0;
            while (!cancellationToken.IsCancellationRequested)
            {
                var ready = WaitFor(micSamples, micCursor + frameSamples, cancellationToken);
                if (monitor != IntPtr.Zero)
                    await Task.WhenAll(ready, WaitFor(monitorSamples, monitorCursor + frameSamples, cancellationToken));
                else
                    await ready;

                var micFrame = micSamples.Slice(micCursor, frameSamples);
                var loopFrame = monitor != IntPtr.Zero
                    ? monitorSamples.Slice(monitorCursor, frameSamples)
                    : new float[frameSamples];
                yield return new CapturePair(micFrame, loopFrame);
                micCursor += frameSamples;
                monitorCursor += frameSamples;
            }
        }
        finally
        {
            stop.Cancel();
            try
            {
                await Task.WhenAll(reads);
            }
            catch (Exception)
            {
            }

            Free(mic);
            Free(monitor);
        }
    }

    public static bool Available()
    {
        var spec = Spec();
        var handle = SimpleNew(IntPtr.Zero, "shadow-detector", Record, null, "shadow-detector-open", ref spec, IntPtr.Zero, IntPtr.Zero, out _);
        if (handle == IntPtr.Zero)
            return false;

        SimpleFree(handle);
        return true;
    }

    private static PaSampleSpec Spec() => new()
    {
        Format = Float32Le,
        Rate = AcousticSensor.SampleRate,
        Channels = 1
    };

    private static void ReadLoop(IntPtr stream, SampleBuffer target, CancellationToken cancellationToken)
    {
        var bytes = new byte[AcousticSensor.SampleRate / 100 * 4];
        var floats = new float[bytes.Length / 4];
        while (!cancellationToken.IsCancellationRequested)
        {
            if (SimpleRead(stream, bytes, bytes.Length, out _) != 0)
                break;

            Buffer.BlockCopy(bytes, 0, floats, 0, bytes.Length);
            target.Add(floats);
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
        var bytes = new byte[samples.Length * 4];
        Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
        if (SimpleWrite(stream, bytes, bytes.Length, out int error) != 0)
            throw new InvalidOperationException($"Speaker write failed ({Error(error)}).");
    }

    private static IntPtr Open(int direction, string? device, ref PaSampleSpec spec, string name)
    {
        var handle = SimpleNew(IntPtr.Zero, "shadow-detector", direction, device, name, ref spec, IntPtr.Zero, IntPtr.Zero, out int error);
        if (handle == IntPtr.Zero)
            throw new InvalidOperationException($"Could not open audio ({Error(error)}). Linux needs PulseAudio or PipeWire.");

        return handle;
    }

    private static IntPtr TryOpen(int direction, string? device, ref PaSampleSpec spec, string name)
    {
        try
        {
            return Open(direction, device, ref spec, name);
        }
        catch (InvalidOperationException)
        {
            return IntPtr.Zero;
        }
        catch (DllNotFoundException)
        {
            return IntPtr.Zero;
        }
    }

    private static void Free(IntPtr handle)
    {
        if (handle != IntPtr.Zero)
            SimpleFree(handle);
    }

    private static string Error(int code)
    {
        var pointer = SimpleStrerror(code);
        return pointer == IntPtr.Zero ? code.ToString() : Marshal.PtrToStringUTF8(pointer) ?? code.ToString();
    }

    [DllImport("libpulse-simple.so.0", EntryPoint = "pa_simple_new")]
    private static extern IntPtr SimpleNew(
        IntPtr server,
        string name,
        int direction,
        string? device,
        string streamName,
        ref PaSampleSpec spec,
        IntPtr channelMap,
        IntPtr attributes,
        out int error);

    [DllImport("libpulse-simple.so.0", EntryPoint = "pa_simple_read")]
    private static extern int SimpleRead(IntPtr stream, byte[] data, int bytes, out int error);

    [DllImport("libpulse-simple.so.0", EntryPoint = "pa_simple_write")]
    private static extern int SimpleWrite(IntPtr stream, byte[] data, int bytes, out int error);

    [DllImport("libpulse-simple.so.0", EntryPoint = "pa_simple_free")]
    private static extern void SimpleFree(IntPtr stream);

    [DllImport("libpulse.so.0", EntryPoint = "pa_strerror")]
    private static extern IntPtr SimpleStrerror(int error);

    [StructLayout(LayoutKind.Sequential)]
    private struct PaSampleSpec
    {
        public int Format;
        public int Rate;
        public byte Channels;
    }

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
