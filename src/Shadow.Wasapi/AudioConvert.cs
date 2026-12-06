using NAudio.Wave;

namespace Shadow.Wasapi;

internal static class AudioConvert
{
    private static readonly Guid IeeeFloat = new("00000003-0000-0010-8000-00AA00389B71");

    public static float[] ToMono(byte[] buffer, int byteCount, WaveFormat format)
    {
        int channels = Math.Max(1, format.Channels);
        int bytesPerSample = format.BitsPerSample / 8;
        if (bytesPerSample <= 0)
            throw new NotSupportedException($"Unsupported sample size: {format.BitsPerSample} bits.");

        int frameSize = bytesPerSample * channels;
        int frames = byteCount / frameSize;
        var mono = new float[frames];
        bool isFloat = IsFloat(format);
        for (int i = 0; i < frames; i++)
        {
            float sum = 0;
            for (int channel = 0; channel < channels; channel++)
            {
                int offset = i * frameSize + channel * bytesPerSample;
                sum += ReadSample(buffer, offset, isFloat, format.BitsPerSample);
            }

            mono[i] = sum / channels;
        }

        return mono;
    }

    public static byte[] FromMono(ReadOnlySpan<float> mono, WaveFormat format)
    {
        int channels = Math.Max(1, format.Channels);
        int bytesPerSample = format.BitsPerSample / 8;
        var bytes = new byte[mono.Length * channels * bytesPerSample];
        bool isFloat = IsFloat(format);
        for (int i = 0; i < mono.Length; i++)
        {
            float sample = Math.Clamp(mono[i], -1f, 1f);
            for (int channel = 0; channel < channels; channel++)
            {
                int offset = (i * channels + channel) * bytesPerSample;
                WriteSample(bytes, offset, sample, isFloat, format.BitsPerSample);
            }
        }

        return bytes;
    }

    public static float[] Resample(ReadOnlySpan<float> input, int fromRate, int toRate)
    {
        if (input.Length == 0)
            return [];

        if (fromRate == toRate)
            return input.ToArray();

        double ratio = (double)toRate / fromRate;
        int length = Math.Max(1, (int)Math.Round(input.Length * ratio));
        var output = new float[length];
        int last = input.Length - 1;
        for (int i = 0; i < length; i++)
        {
            double source = i / ratio;
            int left = (int)source;
            if (left >= last)
            {
                output[i] = input[last];
                continue;
            }

            double fraction = source - left;
            output[i] = (float)(input[left] * (1 - fraction) + input[left + 1] * fraction);
        }

        return output;
    }

    public static float[] Fit(float[] samples, int length)
    {
        if (samples.Length == length)
            return samples;

        var output = new float[length];
        Array.Copy(samples, output, Math.Min(samples.Length, length));
        return output;
    }

    private static bool IsFloat(WaveFormat format)
    {
        if (format.Encoding == WaveFormatEncoding.IeeeFloat)
            return true;

        return format is WaveFormatExtensible extensible && extensible.SubFormat == IeeeFloat;
    }

    private static float ReadSample(byte[] buffer, int offset, bool isFloat, int bits)
    {
        if (isFloat && bits == 32)
            return BitConverter.ToSingle(buffer, offset);

        if (!isFloat && bits == 16)
            return BitConverter.ToInt16(buffer, offset) / 32768f;

        if (!isFloat && bits == 32)
            return BitConverter.ToInt32(buffer, offset) / 2147483648f;

        if (!isFloat && bits == 24)
        {
            int sample = buffer[offset] | (buffer[offset + 1] << 8) | (buffer[offset + 2] << 16);
            if ((sample & 0x800000) != 0)
                sample |= unchecked((int)0xFF000000);
            return sample / 8388608f;
        }

        throw new NotSupportedException($"Unsupported capture format: {(isFloat ? "float" : "pcm")} {bits}-bit.");
    }

    private static void WriteSample(byte[] buffer, int offset, float sample, bool isFloat, int bits)
    {
        if (isFloat && bits == 32)
        {
            BitConverter.TryWriteBytes(buffer.AsSpan(offset), sample);
            return;
        }

        if (!isFloat && bits == 16)
        {
            short value = (short)Math.Clamp((int)Math.Round(sample * 32767f), short.MinValue, short.MaxValue);
            BitConverter.TryWriteBytes(buffer.AsSpan(offset), value);
            return;
        }

        if (!isFloat && bits == 32)
        {
            int value = (int)Math.Clamp(Math.Round(sample * 2147483647.0), int.MinValue, int.MaxValue);
            BitConverter.TryWriteBytes(buffer.AsSpan(offset), value);
            return;
        }

        if (!isFloat && bits == 24)
        {
            int value = (int)Math.Clamp(Math.Round(sample * 8388607.0), -8388608, 8388607);
            buffer[offset] = (byte)value;
            buffer[offset + 1] = (byte)(value >> 8);
            buffer[offset + 2] = (byte)(value >> 16);
            return;
        }

        throw new NotSupportedException($"Unsupported playback format: {(isFloat ? "float" : "pcm")} {bits}-bit.");
    }
}
