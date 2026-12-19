using System.Text.Json;
using XRay.Core.Labelling;
using XRay.Core.Models;

namespace XRay.Core.Tests;

public class FixCarrierTests
{
    private static readonly XRayPerson _bob = new(0, "Bob", null, "1", null);
    private static readonly XRayPerson _eve = new(1, "Eve", null, null, null);

    [Fact]
    public void Signature_KeepsSimilarity()
    {
        var random = new Random(1);
        var face = TestData.Identity(random);
        var other = TestData.Identity(random);
        var between = face.Zip(other, (a, b) => a + (b / 2)).ToArray();
        VectorMath.Normalize(between);

        Assert.Equal(1, FaceSignature.Similarity(FaceSignature.Of(face), FaceSignature.Of(face)), 1e-9);
        Assert.Equal(VectorMath.Dot(face, between), FaceSignature.Similarity(FaceSignature.Of(face), FaceSignature.Of(between)), 0.01);
        Assert.Equal(0, FaceSignature.Similarity(FaceSignature.Of(face), []));
    }

    [Fact]
    public void Carry_FindsTheSameFacesUnderNewNumbers()
    {
        var random = new Random(1);
        var (face, hidden, stranger, gone) = (Signature(random), Signature(random), Signature(random), Signature(random));

        // The cast has been reordered since, and one person is no longer in it.
        var result = Saved(Document([_eve with { Id = 0 }, _bob with { Id = 1 }], stranger, hidden, face));
        var (document, placed) = FixCarrier.Carry(
            result,
            [new(face, _bob), new(hidden, null), new(gone, _bob), new(stranger, new XRayPerson(2, "Left", null, "3", null))]);

        Assert.Equal([2, 1, null, null], placed.Select(c => c?.Id));
        Assert.Equal([null, null, 1], document.Clusters.Select(c => c.PersonId));
        Assert.Equal([false, true, true], document.Clusters.Select(c => c.Corrected));
    }

    [Fact]
    public void Carry_LeavesResultsWithoutSignaturesAlone()
    {
        var (document, placed) = FixCarrier.Carry(Document([_bob], [null]), [new(Signature(new Random(1)), _bob)]);

        Assert.Null(Assert.Single(placed));
        Assert.False(Assert.Single(document.Clusters).Corrected);
    }

    private static byte[] Signature(Random random) => FaceSignature.Of(TestData.Identity(random));

    private static XRayDocument Saved(XRayDocument document)
        => JsonSerializer.Deserialize<XRayDocument>(JsonSerializer.Serialize(document, XRayDocument.JsonOptions), XRayDocument.JsonOptions)!;

    private static XRayDocument Document(IReadOnlyList<XRayPerson> people, params byte[]?[] signatures) => new()
    {
        GeneratedAt = default,
        Duration = 100,
        Media = new MediaFingerprint(1, default),
        People = people,
        Scenes = [new(0, 100)],
        Clusters = signatures.Select((s, i) => new XRayCluster(i, null, 0, 0, [], [new(0, 10)], Signature: s)).ToList()
    };
}
