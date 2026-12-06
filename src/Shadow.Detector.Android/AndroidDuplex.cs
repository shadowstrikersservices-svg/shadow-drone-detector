using Android.Media;
using Shadow.Acoustic;

namespace Shadow.Detector.Android;

public sealed class AndroidDuplex : IAcousticDuplex
{
    private readonly AcousticSensor _sensor;

    public AndroidDuplex(AcousticSensor sensor)
    {
        _sensor = sensor;
    }

    public Task<CapturePair> ProbeAsync(ReadOnlyMemory<float> pulse, int recordSamples, CancellationToken cancellationToken)
    {
        var pulseCopy = pulse.ToArray();
        int samples = Math.Max(recordSamples, AcousticSensor.SampleRate * 2 / 5);
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var player = OpenPlayer();
            using var mic = OpenMic();
            mic.StartRecording();
            player.Play();
            var played = new float[pulseCopy.Length + AcousticSensor.SampleRate / 5];
            pulseCopy.CopyTo(played, 0);
            Write(player, played);

            var recorded = ReadSamples(mic, samples, cancellationToken);
            player.Stop();
            mic.Stop();
            var loopback = _sensor.PlaybackLoopback(recorded, pulseCopy);
            return new CapturePair(recorded, loopback);
        }, cancellationToken);
    }

    public async IAsyncEnumerable<CapturePair> ListenAsync(
        int frameSamples,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var mic = OpenMic();
        mic.StartRecording();
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var frame = await Task.Run(() => ReadSamples(mic, frameSamples, cancellationToken), cancellationToken);
                yield return new CapturePair(frame, new float[frame.Length]);
            }
        }
        finally
        {
            mic.Stop();
        }
    }

    private static AudioRecord OpenMic()
    {
        var encoding = Encoding.Pcm16bit;
        int min = AudioRecord.GetMinBufferSize(AcousticSensor.SampleRate, ChannelIn.Mono, encoding);
        if (min <= 0)
            throw new InvalidOperationException("This phone cannot open the microphone at 48 kHz.");

        var record = new AudioRecord(AudioSource.Mic, AcousticSensor.SampleRate, ChannelIn.Mono, encoding, Math.Max(min, AcousticSensor.SampleRate));
        if (record.State != State.Initialized)
            throw new InvalidOperationException("Microphone did not start. Allow microphone access for Shadow Detector.");

        return record;
    }

    private static AudioTrack OpenPlayer()
    {
        var encoding = Encoding.Pcm16bit;
        int min = AudioTrack.GetMinBufferSize(AcousticSensor.SampleRate, ChannelOut.Mono, encoding);
        if (min <= 0)
            throw new InvalidOperationException("This phone cannot open the speaker at 48 kHz.");

        var track = new AudioTrack.Builder()
            .SetAudioAttributes(new AudioAttributes.Builder()
                .SetUsage(AudioUsageKind.Media)!
                .SetContentType(AudioContentType.Music)!
                .Build())!
            .SetAudioFormat(new AudioFormat.Builder()
                .SetEncoding(encoding)!
                .SetSampleRate(AcousticSensor.SampleRate)!
                .SetChannelMask(ChannelOut.Mono)!
                .Build())!
            .SetBufferSizeInBytes(Math.Max(min, AcousticSensor.SampleRate))!
            .SetTransferMode(AudioTrackMode.Stream)!
            .Build();
        if (track.State != AudioTrackState.Initialized)
            throw new InvalidOperationException("Speaker did not start.");

        return track;
    }

    private static void Write(AudioTrack track, float[] samples)
    {
        var pcm = new short[samples.Length];
        for (int i = 0; i < samples.Length; i++)
            pcm[i] = (short)Math.Clamp((int)Math.Round(samples[i] * 32767.0), short.MinValue, short.MaxValue);

        int offset = 0;
        while (offset < pcm.Length)
        {
            int wrote = track.Write(pcm, offset, pcm.Length - offset);
            if (wrote <= 0)
                throw new InvalidOperationException("Speaker write failed.");
            offset += wrote;
        }
    }

    private static float[] ReadSamples(AudioRecord record, int samples, CancellationToken cancellationToken)
    {
        var output = new float[samples];
        var pcm = new short[Math.Min(samples, 2048)];
        int filled = 0;
        while (filled < samples)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int want = Math.Min(pcm.Length, samples - filled);
            int read = record.Read(pcm, 0, want);
            if (read <= 0)
                break;

            for (int i = 0; i < read; i++)
                output[filled + i] = pcm[i] / 32768f;
            filled += read;
        }

        return output;
    }
}
