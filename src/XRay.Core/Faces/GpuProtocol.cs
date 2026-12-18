using XRay.Core.Imaging;

namespace XRay.Core.Faces;

/// <summary>
/// What <see cref="GpuFaceAnalyzer"/> and its program say to each other. The program sends <see cref="Ready"/> once
/// its models run, then answers each frame with the faces in it until its input closes.
/// </summary>
public static class GpuProtocol
{
    private const int Ready = 0x58524159;
    private const int MaxFaces = 10_000;
    private const int MaxEmbedding = 4096;

    /// <summary>The program's side: answers frames until <paramref name="input"/> ends.</summary>
    public static void Serve(Stream input, Stream output, IFaceAnalyzer analyzer)
    {
        using var reader = new BinaryReader(input);
        using var writer = new BinaryWriter(new BufferedStream(output));
        writer.Write(Ready);
        writer.Flush();
        while (true)
        {
            int width;
            try
            {
                width = reader.ReadInt32();
            }
            catch (EndOfStreamException)
            {
                return;
            }

            var height = reader.ReadInt32();
            var pixels = new byte[checked(width * height * 3)];
            input.ReadExactly(pixels);
            var faces = analyzer.AnalyzeAsync(new RgbFrame(width, height, pixels), CancellationToken.None).GetAwaiter().GetResult();
            writer.Write(faces.Count);
            foreach (var face in faces)
            {
                writer.Write(face.Box.Left);
                writer.Write(face.Box.Top);
                writer.Write(face.Box.Right);
                writer.Write(face.Box.Bottom);
                writer.Write(face.Score);
                writer.Write(face.Quality);
                writer.Write(face.Embedding.Length);
                foreach (var value in face.Embedding)
                {
                    writer.Write(value);
                }
            }

            writer.Flush();
        }
    }

    internal static void ReadReady(BinaryReader reader)
    {
        if (reader.ReadInt32() != Ready)
        {
            throw new InvalidDataException("The GPU program sent something unexpected.");
        }
    }

    internal static void WriteFrame(Stream output, RgbFrame frame)
    {
        Span<byte> header = stackalloc byte[2 * sizeof(int)];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(header, frame.Width);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(header[sizeof(int)..], frame.Height);
        output.Write(header);
        output.Write(frame.Pixels, 0, frame.Width * frame.Height * 3);
        output.Flush();
    }

    internal static IReadOnlyList<DetectedFace> ReadFaces(BinaryReader reader)
    {
        var faces = new DetectedFace[ReadCount(reader, MaxFaces)];
        for (var i = 0; i < faces.Length; i++)
        {
            var box = new FaceBox(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            var score = reader.ReadSingle();
            var quality = reader.ReadSingle();
            var embedding = new float[ReadCount(reader, MaxEmbedding)];
            for (var j = 0; j < embedding.Length; j++)
            {
                embedding[j] = reader.ReadSingle();
            }

            faces[i] = new DetectedFace(box, score, embedding, quality);
        }

        return faces;
    }

    private static int ReadCount(BinaryReader reader, int max)
    {
        var count = reader.ReadInt32();
        return count >= 0 && count <= max ? count : throw new InvalidDataException("The GPU program sent something unexpected.");
    }
}
