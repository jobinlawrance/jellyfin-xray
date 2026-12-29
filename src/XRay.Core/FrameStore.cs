using System.Text;
using XRay.Core.Imaging;
using XRay.Core.Media;
using XRay.Core.Models;

namespace XRay.Core;

/// <summary>
/// The frames of a title, kept as WebP in one file as they are looked at, so newer models can look at them again
/// without reading the video. About 75-150 MB a film at 1280 pixels wide.
/// </summary>
internal sealed class FrameStore : IDisposable
{
    // Changes whenever the layout or the size of kept frames does.
    private const string Format = "xray-frames-1";
    private const int Quality = 75;
    private const double MaxStart = 15;
    private const double MaxGap = 60;

    private readonly FileStream _stream;
    private readonly BinaryWriter _writer;
    private readonly List<(double Time, long Offset, int Length)> _index = [];

    private FrameStore(FileStream stream)
    {
        _stream = stream;
        _writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
    }

    /// <summary>The times of the frames kept, in order.</summary>
    public IReadOnlyList<double> Times => _index.Select(i => i.Time).ToList();

    /// <summary>
    /// Whether kept frames span the whole title, as an analysis that kept them from its start leaves them, not one
    /// that turned keeping on halfway.
    /// </summary>
    public static bool Covers(IReadOnlyList<double> times, double duration)
    {
        // Frames are at most a few seconds apart, the first at the very start.
        return times.Count > 0
            && times[0] <= Math.Min(MaxStart, duration * 0.1)
            && times[^1] >= duration - WatchLog.EndSlack(duration)
            && times.Zip(times.Skip(1), (a, b) => b - a).DefaultIfEmpty(0).Max() <= MaxGap;
    }

    /// <summary>Opens the frames kept at <paramref name="path"/>, or starts keeping them there.</summary>
    /// <param name="media">The file the frames are from. Frames of any other are discarded.</param>
    public static FrameStore Open(string path, MediaFingerprint media)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
        try
        {
            var store = new FrameStore(stream);
            store.Restore(media);
            return store;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>Keeps a frame, unless one at that time or later is already kept, as when carrying on after a stop.</summary>
    public void Add(RgbFrame frame)
    {
        if (_index.Count > 0 && frame.Time <= _index[^1].Time)
        {
            return;
        }

        var webp = ImageLoader.ToWebP(frame, Quality);
        _stream.Position = _stream.Length;
        _writer.Write(frame.Time);
        _writer.Write(webp.Length);
        var offset = _stream.Position;
        _writer.Write(webp);
        _writer.Flush();
        _index.Add((frame.Time, offset, webp.Length));
    }

    /// <summary>Reads the kept frames from <paramref name="after"/> on, in order.</summary>
    public IEnumerable<RgbFrame> Read(double after = double.NegativeInfinity)
    {
        foreach (var (time, offset, length) in _index.Where(i => i.Time > after).ToList())
        {
            var bytes = new byte[length];
            _stream.Position = offset;
            _stream.ReadExactly(bytes);
            yield return ImageLoader.FromWebP(bytes, time);
        }
    }

    public void Dispose()
    {
        _writer.Dispose();
        _stream.Dispose();
    }

    private void Restore(MediaFingerprint media)
    {
        using var reader = new BinaryReader(_stream, Encoding.UTF8, leaveOpen: true);
        var intact = 0L;
        try
        {
            if (_stream.Length > 0 && reader.ReadString() == Format && reader.ReadInt64() == media.Size && reader.ReadInt64() == media.ModifiedUtc.Ticks)
            {
                intact = _stream.Position;
                while (_stream.Position < _stream.Length)
                {
                    var time = reader.ReadDouble();
                    var length = reader.ReadInt32();
                    var offset = _stream.Position;
                    if (length <= 0 || offset + length > _stream.Length)
                    {
                        break;
                    }

                    _stream.Position = offset + length;
                    _index.Add((time, offset, length));
                    intact = _stream.Position;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or EndOfStreamException or FormatException)
        {
            // Cut off while being written. Everything up to here is still good.
        }

        _stream.SetLength(intact);
        _stream.Position = intact;
        if (intact == 0)
        {
            _writer.Write(Format);
            _writer.Write(media.Size);
            _writer.Write(media.ModifiedUtc.Ticks);
            _writer.Flush();
        }
    }
}
