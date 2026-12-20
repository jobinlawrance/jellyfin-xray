using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;
using XRay.Core.Clustering;
using XRay.Core.Faces;
using XRay.Core.Imaging;
using XRay.Core.Labelling;
using XRay.Core.Media;
using XRay.Core.Models;

namespace XRay.Core.Tests;

public sealed class CastUpdateTests : IDisposable
{
    private static readonly XRayPerson _ann = new(0, "Ann", null, "1", null);
    private static readonly XRayPerson _bob = new(1, "Bob", null, "2", null);
    private readonly string _folder = Directory.CreateTempSubdirectory("xray-cast").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task Rename_NamesSavedFacesFromTheNewCast()
    {
        var random = new Random(1);
        var (ann, bob) = (TestData.Identity(random), TestData.Identity(random));
        var saved = Document([_ann], Cluster(0, 0, ann), Cluster(1, null, bob));

        // Seen by the width of their portraits. Bob is now billed first, which changes Ann's number.
        using var analyzer = new Portraits(new() { [100] = ann, [101] = bob });
        var cast = new[] { new CastMember("Bob", null, "2", null, [Picture(101)]), new CastMember("Ann", null, "1", null, [Picture(100)]) };
        var pipeline = new XRayPipeline(analyzer, new FfmpegOptions(), NullLogger.Instance);
        var renamed = await pipeline.RenameAsync(saved, new AnalysisRequest("gone.mkv", cast, []), default);
        await pipeline.RenameAsync(saved, new AnalysisRequest("gone.mkv", cast, []), default);

        Assert.Equal(["Ann", "Bob"], renamed!.Clusters.Select(c => renamed.People[c.PersonId!.Value].Name));
        Assert.All(renamed.Clusters, c => Assert.True(c.IsShown(0.4)));
        Assert.Equal(saved.Clusters.Select(c => c.Appearances), renamed.Clusters.Select(c => c.Appearances));
        Assert.NotEqual(saved.GeneratedAt, renamed.GeneratedAt);
        Assert.Equal(2, analyzer.Looks);
    }

    [Fact]
    public async Task Rename_NeedsToKnowWhatFacesLookLike()
    {
        using var analyzer = new Portraits([]);
        var saved = Document([_ann], Cluster(0, 0, TestData.Identity(new Random(1))) with { Signature = null });

        Assert.Null(await new XRayPipeline(analyzer, new FfmpegOptions(), NullLogger.Instance).RenameAsync(saved, new AnalysisRequest("gone.mkv", [], []), default));
    }

    [Fact]
    public void KeepCorrections_FollowsPeopleToTheirNewNumbers()
    {
        var face = TestData.Identity(new Random(1));
        var eve = new XRayPerson(2, "Eve", null, "3", null);
        var current = Document([_ann, _bob, eve], Cluster(0, 1, face), Cluster(1, null, face), Cluster(2, 2, face), Cluster(3, 0, face))
            .WithCorrection(0, 1).WithCorrection(1, null).WithCorrection(2, 2);

        // Eve is gone from the new cast, in which everyone has another number.
        var renamed = Document([_bob with { Id = 0 }, _ann with { Id = 1 }], Cluster(0, 1, face), Cluster(1, 1, face), Cluster(2, null, face), Cluster(3, 1, face));
        var updated = CastUpdate.KeepCorrections(current, renamed);

        Assert.Equal(["Bob", "Ann", "Eve"], updated.People.Select(p => p.Name));
        Assert.Equal([0, null, 2, 1], updated.Clusters.Select(c => c.PersonId));
        Assert.Equal([true, true, true, false], updated.Clusters.Select(c => c.Corrected));
    }

    [Fact]
    public void RestoredClustersStillKnowWhoWasSeenTogether()
    {
        FaceCluster At(params double[] starts) => new(TestData.Identity(new Random(1)), starts.Select(s => new TimeRange(s, s + 2)).ToList());

        Assert.True(At(0, 10).SharesFrameWith(At(4, 10)));
        Assert.False(At(0, 10).SharesFrameWith(At(2, 8, 12)));
    }

    private static XRayCluster Cluster(int id, int? person, float[] face)
        => new(id, person, person is null ? 0 : 0.9, 0.6, [], [new(id * 20, (id * 20) + 10)], Signature: FaceSignature.Of(face));

    private static XRayDocument Document(IReadOnlyList<XRayPerson> people, params XRayCluster[] clusters) => new()
    {
        GeneratedAt = default,
        Duration = 100,
        Media = new MediaFingerprint(1, default),
        People = people,
        Scenes = [new(0, 100)],
        Clusters = clusters
    };

    private string Picture(int width)
    {
        var path = Path.Combine(_folder, $"{width}.png");
        using var bitmap = new SKBitmap(width, 100);
        using var file = File.Create(path);
        bitmap.Encode(file, SKEncodedImageFormat.Png, 100);
        return path;
    }

    private sealed class Portraits(Dictionary<int, float[]> faces) : IFaceAnalyzer
    {
        public int Looks { get; private set; }

        public bool UsesGpu => false;

        public void Dispose()
        {
        }

        public Task<IReadOnlyList<DetectedFace>> AnalyzeAsync(RgbFrame frame, CancellationToken cancellationToken)
        {
            Looks++;
            return Task.FromResult<IReadOnlyList<DetectedFace>>([TestData.Face(faces[frame.Width])]);
        }
    }
}
