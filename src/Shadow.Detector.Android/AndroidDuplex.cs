using Android.App;
using Android.Content;
using Android.Media;
using Android.Media.Projection;
using Shadow.Acoustic;

namespace Shadow.Detector.Android;

/// <summary>
/// Same listen and probe contract as the Windows WASAPI host.
/// Playback capture is the speaker loopback. Without it, listen still returns the mic,
/// and probe lines the chirp up with the direct hit.
/// </summary>
public sealed class AndroidDuplex : IAcousticDuplex
{
    private readonly AcousticSensor _sensor;
    private readonly MediaProjection? _projection;

    public AndroidDuplex(AcousticSensor sensor, MediaProjection? projection = null)
    {
        _sensor = sensor;
        _projection = projection;
    }

    public bool SpeakerTap { get; private set; }

    public Task<CapturePair> ProbeAsync(ReadOnlyMemory<float> pulse, int recordSamples, CancellationToken cancellationToken)
    {
        var pulseCopy = pulse.ToArray();
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            int? previousVolume = RaiseSpeaker();
            try
            {
            using var player = OpenPlayer();
            using var mic = OpenMic();
            using var loop = OpenPlayback();
            SpeakerTap = loop != null;
            mic.StartRecording();
            loop?.StartRecording();
            player.Play();
            var played = new float[pulseCopy.Length + AcousticSensor.SampleRate / 5];
            pulseCopy.CopyTo(played, 0);
            Write(player, played);

            var micTask = Task.Run(() => ReadSamples(mic, recordSamples, cancellationToken), CancellationToken.None);
            var loopTask = loop == null
                ? Task.FromResult<float[]?>(null)
                : Task.Run(() => (float[]?)ReadSamples(loop, recordSamples, cancellationToken), CancellationToken.None);
            Task.WaitAll(micTask, loopTask);
            player.Stop();
            mic.Stop();
            loop?.Stop();

            var recorded = micTask.Result;
            var capturedLoop = loopTask.Result;
            var loopback = capturedLoop != null && LevelOf(capturedLoop) > 1e-4f
                ? capturedLoop
                : _sensor.PlaybackLoopback(recorded, pulseCopy);
            return new CapturePair(recorded, loopback);
            }
            finally
            {
                if (previousVolume is int level)
                    RestoreSpeaker(level);
            }
        }, cancellationToken);
    }

    public async IAsyncEnumerable<CapturePair> ListenAsync(
        int frameSamples,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var mic = OpenMic();
        using var loop = OpenPlayback();
        SpeakerTap = loop != null;
        mic.StartRecording();
        loop?.StartRecording();
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var micTask = Task.Run(() => ReadSamples(mic, frameSamples, cancellationToken), CancellationToken.None);
                var loopTask = loop == null
                    ? Task.FromResult(new float[frameSamples])
                    : Task.Run(() => ReadSamples(loop, frameSamples, cancellationToken), CancellationToken.None);
                await Task.WhenAll(micTask, loopTask);
                yield return new CapturePair(micTask.Result, loopTask.Result);
            }
        }
        finally
        {
            mic.Stop();
            loop?.Stop();
        }
    }

    private AudioRecord? OpenPlayback()
    {
        if (_projection == null || !OperatingSystem.IsAndroidVersionAtLeast(29))
            return null;

        try
        {
            var config = new AudioPlaybackCaptureConfiguration.Builder(_projection)
                .AddMatchingUsage(AudioUsageKind.Media)!
                .AddMatchingUsage(AudioUsageKind.Game)!
                .AddMatchingUsage(AudioUsageKind.Unknown)!
                .Build();
            var format = new AudioFormat.Builder()
                .SetEncoding(Encoding.Pcm16bit)!
                .SetSampleRate(AcousticSensor.SampleRate)!
                .SetChannelMask((ChannelOut)(int)ChannelIn.Mono)!
                .Build();
            int min = AudioRecord.GetMinBufferSize(AcousticSensor.SampleRate, ChannelIn.Mono, Encoding.Pcm16bit);
            if (config == null || format == null || min <= 0)
                return null;

            var record = new AudioRecord.Builder()
                .SetAudioPlaybackCaptureConfig(config)!
                .SetAudioFormat(format)!
                .SetBufferSizeInBytes(Math.Max(min, AcousticSensor.SampleRate * 2))!
                .Build();
            return record != null && record.State == State.Initialized ? record : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static AudioRecord OpenMic()
    {
        var encoding = Encoding.Pcm16bit;
        int min = AudioRecord.GetMinBufferSize(AcousticSensor.SampleRate, ChannelIn.Mono, encoding);
        if (min <= 0)
            throw new InvalidOperationException("This phone cannot open the microphone at 48 kHz.");

        var record = new AudioRecord(
            AudioSource.Mic,
            AcousticSensor.SampleRate,
            ChannelIn.Mono,
            encoding,
            Math.Max(min, AcousticSensor.SampleRate * 2));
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

        var attributes = new AudioAttributes.Builder()
            .SetUsage(AudioUsageKind.Media)!
            .SetContentType(AudioContentType.Music)!;
        if (OperatingSystem.IsAndroidVersionAtLeast(29))
            attributes.SetAllowedCapturePolicy(CapturePolicies.ByAll);

        var format = new AudioFormat.Builder()
            .SetEncoding(encoding)!
            .SetSampleRate(AcousticSensor.SampleRate)!
            .SetChannelMask(ChannelOut.Mono)!
            .Build();
        var builtAttributes = attributes.Build();
        if (builtAttributes == null || format == null)
            throw new InvalidOperationException("Speaker did not start.");

        var track = new AudioTrack.Builder()
            .SetAudioAttributes(builtAttributes)!
            .SetAudioFormat(format)!
            .SetBufferSizeInBytes(Math.Max(min, AcousticSensor.SampleRate))!
            .SetTransferMode(AudioTrackMode.Stream)!
            .Build();
        if (track == null || track.State != AudioTrackState.Initialized)
            throw new InvalidOperationException("Speaker did not start.");

        track.SetVolume(1f);
        return track;
    }

    private static int? RaiseSpeaker()
    {
        try
        {
            var manager = (AudioManager?)Application.Context.GetSystemService(Context.AudioService);
            if (manager == null)
                return null;

            var stream = global::Android.Media.Stream.Music;
            int previous = manager.GetStreamVolume(stream);
            int max = manager.GetStreamMaxVolume(stream);
            manager.SetStreamVolume(stream, max, (VolumeNotificationFlags)0);
            return previous;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static void RestoreSpeaker(int level)
    {
        try
        {
            var manager = (AudioManager?)Application.Context.GetSystemService(Context.AudioService);
            manager?.SetStreamVolume(global::Android.Media.Stream.Music, level, (VolumeNotificationFlags)0);
        }
        catch (Exception)
        {
        }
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

    private static float LevelOf(float[] samples)
    {
        double sum = 0;
        for (int i = 0; i < samples.Length; i++)
            sum += (double)samples[i] * samples[i];
        return samples.Length == 0 ? 0 : (float)Math.Sqrt(sum / samples.Length);
    }
}
