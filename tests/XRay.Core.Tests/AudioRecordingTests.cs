using XRay.Core.Voice;

namespace XRay.Core.Tests;

public sealed class AudioRecordingTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "xray-audio-test-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task AssemblesPartsAtTheirStartTimes()
    {
        var recording = new AudioRecording(_folder);

        // A first run that stopped after 1 s, and a second that carried on from 0.5 s and ran to the end.
        await File.WriteAllBytesAsync(recording.PartFrom(0), Samples(16000, 1));
        await File.WriteAllBytesAsync(recording.PartFrom(0.5), Samples(24000, 2));

        var audio = await recording.AssembleAsync(2, CancellationToken.None);

        Assert.NotNull(audio);
        Assert.Equal(32000, audio.Length);
        Assert.Equal(1, audio[7999]);
        Assert.Equal(2, audio[8000]);
        Assert.Equal(2, audio[31999]);
        Assert.Equal(2.5, recording.Recorded, 3);

        recording.Clear();
        Assert.Null(await recording.AssembleAsync(2, CancellationToken.None));
    }

    [Fact]
    public async Task FillsFromAStreamThatSplitsSamples()
    {
        var bytes = Enumerable.Range(0, 1000).SelectMany(i => BitConverter.GetBytes((short)i)).ToArray();
        var audio = new short[1200];

        await AudioReader.FillAsync(new TrickleStream(bytes), audio, 100, CancellationToken.None);

        Assert.Equal(Enumerable.Range(0, 1000).Select(i => (short)i), audio.Skip(100).Take(1000));
        Assert.All(audio.Take(100).Concat(audio.Skip(1100)), s => Assert.Equal(0, s));
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private static byte[] Samples(int count, short value)
        => Enumerable.Repeat(value, count).SelectMany(BitConverter.GetBytes).ToArray();

    /// <summary>Hands out one to three bytes at a time, as a pipe may.</summary>
    private sealed class TrickleStream(byte[] bytes) : MemoryStream(bytes)
    {
        private int _next;

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            => base.ReadAsync(buffer[..Math.Min(buffer.Length, 1 + (_next++ % 3))], cancellationToken);
    }
}
