using System.Text;
using XRay.Core.Faces;
using XRay.Core.Media;
using XRay.Core.Models;

namespace XRay.Core;

/// <summary>What was found in one frame.</summary>
internal sealed record WatchedFrame(double Time, FrameLook Look, IReadOnlyList<DetectedFace> Faces);

/// <summary>
/// Everything seen in a title so far. With a file, each frame is written down as soon as it has been looked at, so
/// an analysis that is stopped carries on from there.
/// </summary>
internal sealed class WatchLog : IDisposable
{
    // Changes whenever the layout, the models or the choice of frames does. Kept logs in an older format are then
    // useless, so an improvement that needs that change needs the video read again (ImprovementNeeds.Video).
    private const string Format = "xray-watch-1";

    private readonly List<WatchedFrame> _frames = [];
    private readonly BinaryWriter? _writer;

    private WatchLog(BinaryWriter? writer) => _writer = writer;

    public IReadOnlyList<WatchedFrame> Frames => _frames;

    /// <summary>
    /// Whether frames reach to near the end of a title, as a finished analysis leaves them. Frames are a few seconds
    /// apart, keyframes at most about 10 s on average, and the end credits may hold none.
    /// </summary>
    public static bool Covers(IReadOnlyList<WatchedFrame> frames, double duration)
        => frames.Count > 0 && frames[^1].Time >= duration - EndSlack(duration);

    /// <summary>
    /// How far before the end a complete analysis may stop, as with closing credits that give no frame: a minute or
    /// 5%, but never more than a tenth of the title, so a short one stopped early doesn't pass for complete.
    /// </summary>
    internal static double EndSlack(double duration) => Math.Min(Math.Max(60, duration * 0.05), duration * 0.1);

    /// <param name="path">Where to keep the log, or null to keep it only in memory.</param>
    /// <param name="media">The file being analysed. A log about any other is discarded.</param>
    public static WatchLog Open(string? path, MediaFingerprint media)
    {
        if (path is null)
        {
            return new WatchLog(null);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
        try
        {
            var log = new WatchLog(new BinaryWriter(stream, Encoding.UTF8));
            log.Restore(stream, media);
            return log;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    public void Add(WatchedFrame frame)
    {
        _frames.Add(frame);
        if (_writer is null)
        {
            return;
        }

        _writer.Write(frame.Time);
        Write(_writer, frame.Look.Colours);
        Write(_writer, frame.Look.Tiles);
        _writer.Write(frame.Faces.Count);
        foreach (var face in frame.Faces)
        {
            Write(_writer, [face.Box.Left, face.Box.Top, face.Box.Right, face.Box.Bottom, face.Score, face.Quality]);
            Write(_writer, face.Embedding);
        }

        _writer.Flush();
    }

    public void Dispose() => _writer?.Dispose();

    private static void Write(BinaryWriter writer, float[] values)
    {
        writer.Write(values.Length);
        foreach (var value in values)
        {
            writer.Write(value);
        }
    }

    private static float[] ReadValues(BinaryReader reader, int expected)
    {
        if (reader.ReadInt32() != expected)
        {
            throw new InvalidDataException("The log is damaged.");
        }

        var values = new float[expected];
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = reader.ReadSingle();
        }

        return values;
    }

    private static WatchedFrame ReadFrame(BinaryReader reader)
    {
        var time = reader.ReadDouble();
        var look = new FrameLook(ReadValues(reader, FrameLook.ColourCount), ReadValues(reader, FrameLook.TileCount));
        var count = reader.ReadInt32();
        var faces = new List<DetectedFace>();
        for (var i = 0; i < count; i++)
        {
            var values = ReadValues(reader, 6);
            faces.Add(new DetectedFace(
                new FaceBox(values[0], values[1], values[2], values[3]),
                values[4],
                ReadValues(reader, ArcFaceEmbedder.VectorLength),
                values[5]));
        }

        return new WatchedFrame(time, look, faces);
    }

    private void Restore(FileStream stream, MediaFingerprint media)
    {
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        var intact = 0L;
        try
        {
            if (reader.ReadString() == Format && reader.ReadInt64() == media.Size && reader.ReadInt64() == media.ModifiedUtc.Ticks)
            {
                intact = stream.Position;
                while (stream.Position < stream.Length)
                {
                    _frames.Add(ReadFrame(reader));
                    intact = stream.Position;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException)
        {
            // Cut off while being written. Everything up to here is still good.
        }

        stream.SetLength(intact);
        stream.Position = intact;
        if (intact == 0)
        {
            _writer!.Write(Format);
            _writer.Write(media.Size);
            _writer.Write(media.ModifiedUtc.Ticks);
            _writer.Flush();
        }
    }
}
