namespace Shadow.Acoustic;

public interface IAcousticDuplex
{
    Task<CapturePair> ProbeAsync(ReadOnlyMemory<float> pulse, int recordSamples, CancellationToken cancellationToken);

    IAsyncEnumerable<CapturePair> ListenAsync(int frameSamples, CancellationToken cancellationToken);
}
