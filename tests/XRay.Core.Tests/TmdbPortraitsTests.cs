using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using XRay.Core.Faces;

namespace XRay.Core.Tests;

public sealed class TmdbPortraitsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("xray-tmdb-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task PortraitsAreFetchedOnceAndKept()
    {
        var server = new FakeTmdb("""{"profiles":[{"file_path":"/b.jpg"},{"file_path":"/../evil.jpg"},{"file_path":null},{"file_path":"/a.png"}]}""");

        var first = await Create(server).FindAsync("42", default);
        var requests = server.Requests.ToList();
        var second = await Create(server).FindAsync("42", default);

        Assert.Equal(["0.jpg", "1.png"], first.Select(Path.GetFileName));
        Assert.Equal("/t/p/h632/b.jpg", await File.ReadAllTextAsync(first[0]));
        Assert.Equal(["/3/person/42/images?api_key=key", "/t/p/h632/b.jpg", "/t/p/h632/a.png"], requests);
        Assert.Equal(first, second);
        Assert.Equal(requests, server.Requests);
    }

    [Fact]
    public async Task OldPortraitsAreFetchedAgain()
    {
        var server = new FakeTmdb("""{"profiles":[{"file_path":"/a.jpg"}]}""");
        await Create(server).FindAsync("42", default);
        Directory.SetLastWriteTimeUtc(Path.Combine(_folder, "42"), DateTime.UtcNow.AddDays(-200));

        Assert.Single(await Create(server).FindAsync("42", default));
        Assert.Equal(4, server.Requests.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, 1)]
    [InlineData(HttpStatusCode.InternalServerError, 1)]
    [InlineData(HttpStatusCode.NotFound, 2)]
    public async Task FailuresStopFurtherRequestsButAMissingPersonDoesNot(HttpStatusCode code, int requests)
    {
        var server = new FakeTmdb(string.Empty) { Code = code };
        var portraits = Create(server);

        Assert.Empty(await portraits.FindAsync("42", default));
        Assert.Empty(await portraits.FindAsync("43", default));
        Assert.Equal(requests, server.Requests.Count);
    }

    [Fact]
    public async Task OnlyNumbersAreAskedFor()
    {
        var server = new FakeTmdb("{}");
        Assert.Empty(await Create(server).FindAsync("../42", default));
        Assert.Empty(server.Requests);
    }

    private TmdbPortraits Create(FakeTmdb server) => new(_folder, new HttpClient(server), "key", NullLogger.Instance);

    private sealed class FakeTmdb(string images) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        public HttpStatusCode Code { get; init; } = HttpStatusCode.OK;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var address = request.RequestUri!.PathAndQuery;
            Requests.Add(address);
            return Task.FromResult(new HttpResponseMessage(Code) { Content = new StringContent(address.StartsWith("/3/", StringComparison.Ordinal) ? images : address) });
        }
    }
}
