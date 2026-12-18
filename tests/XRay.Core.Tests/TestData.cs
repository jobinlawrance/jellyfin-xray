using XRay.Core.Clustering;
using XRay.Core.Faces;
using XRay.Core.Media;

namespace XRay.Core.Tests;

internal static class TestData
{
    public const int Dimensions = 512;

    /// <summary>A random unit vector: in 512 dimensions, two of them are almost unrelated.</summary>
    public static float[] Identity(Random random)
    {
        var vector = Enumerable.Range(0, Dimensions).Select(_ => (float)Gaussian(random)).ToArray();
        VectorMath.Normalize(vector);
        return vector;
    }

    /// <summary>An identity seen under noise. Two such views have a similarity near 1 / (1 + noise^2).</summary>
    public static float[] View(float[] identity, Random random, float noise = 0.8f)
    {
        var vector = (float[])identity.Clone();
        VectorMath.AddScaled(vector, Identity(random), noise);
        VectorMath.Normalize(vector);
        return vector;
    }

    public static DetectedFace Face(float[] embedding, float left = 0, float quality = 20)
        => new(new FaceBox(left, 0, left + 100, 100), 0.9f, embedding, quality);

    public static SamplePoint Point(int index, int shot) => new(index, index, shot, new TimeRange(index, index + 1));

    public static FaceTrack Track(float[] embedding, int index, float quality = 20)
    {
        var track = new FaceTrack();
        track.Add(new FaceSighting(Point(index, index), Face(embedding, quality: quality)));
        return track;
    }

    private static double Gaussian(Random random)
        => Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
}
