using System.Text.Json;
using XRay.Core.Models;
using Xunit;

namespace XRay.Core.Tests;

public sealed class XRaySummaryTests
{
    // As saved: two faces of person 0, one of person 1 below the minimum, one corrected to person 2, one unknown.
    private const string Saved = """
        {
          "version": 1, "preview": false, "generatedAt": "2026-12-27T10:00:00Z",
          "media": { "size": 1, "modifiedUtc": "2026-12-01T00:00:00Z" },
          "people": [ { "name": "A" }, { "name": "B" }, { "name": "C" } ],
          "clusters": [
            { "id": 0, "personId": 0, "confidence": 0.9, "appearances": [ { "start": 1, "end": 2 } ] },
            { "id": 1, "personId": 0, "confidence": 0.6 },
            { "id": 2, "personId": 1, "confidence": 0.2 },
            { "id": 3, "personId": 2, "confidence": 1, "corrected": true },
            { "id": 4, "personId": null, "confidence": 0 }
          ]
        }
        """;

    [Fact]
    public void NamedPeople_CountsEachPersonViewersSeeOnce()
    {
        var summary = JsonSerializer.Deserialize<XRaySummary>(Saved, XRayDocument.JsonOptions)!;

        Assert.Equal(2, summary.NamedPeople(0.4));
        Assert.Equal(3, summary.NamedPeople(0.1));
    }

    [Fact]
    public void NamedPeople_IsZeroWithoutClusters()
    {
        var summary = JsonSerializer.Deserialize<XRaySummary>(Saved.Replace("\"clusters\"", "\"other\"", StringComparison.Ordinal), XRayDocument.JsonOptions)!;

        Assert.Equal(0, summary.NamedPeople(0.4));
    }
}
