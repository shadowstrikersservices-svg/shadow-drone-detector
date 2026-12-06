namespace Shadow.Wasapi;

internal sealed class TimedMonoBuffer
{
    private readonly object _gate = new();
    private readonly List<float> _samples = [];
    private long _startTicks;
    private int _sampleRate;

    public bool HasAudio
    {
        get
        {
            lock (_gate)
                return _samples.Count > 0;
        }
    }

    public void Append(float[] mono, int sampleRate)
    {
        lock (_gate)
        {
            if (_samples.Count == 0)
            {
                _startTicks = System.Diagnostics.Stopwatch.GetTimestamp();
                _sampleRate = sampleRate;
            }

            _samples.AddRange(mono);
        }
    }

    public bool Covers(long ticks)
    {
        lock (_gate)
        {
            if (_samples.Count == 0)
                return false;

            return IndexAt(ticks) <= _samples.Count;
        }
    }

    public float[] Slice(long startTicks, long endTicks, out int sampleRate)
    {
        lock (_gate)
        {
            sampleRate = _sampleRate;
            if (_samples.Count == 0 || _sampleRate <= 0)
                return [];

            int start = IndexAt(startTicks);
            int end = IndexAt(endTicks);
            if (end < start)
                (start, end) = (end, start);

            var slice = new float[end - start];
            int copyStart = Math.Max(0, start);
            int copyEnd = Math.Min(_samples.Count, end);
            int dest = copyStart - start;
            for (int i = copyStart; i < copyEnd; i++)
                slice[dest + (i - copyStart)] = _samples[i];
            return slice;
        }
    }

    private int IndexAt(long ticks)
    {
        if (ticks <= _startTicks)
            return (int)Math.Round((ticks - _startTicks) * (double)_sampleRate / System.Diagnostics.Stopwatch.Frequency);

        double seconds = (ticks - _startTicks) / (double)System.Diagnostics.Stopwatch.Frequency;
        return (int)Math.Round(seconds * _sampleRate);
    }
}
