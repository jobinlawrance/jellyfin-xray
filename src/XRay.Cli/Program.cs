using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Intel.ML.OnnxRuntime.EP.OpenVINO;
using Microsoft.Extensions.Logging;
using XRay.Cli;
using XRay.Core;
using XRay.Core.Faces;
using XRay.Core.Imaging;
using XRay.Core.Media;
using XRay.Core.Models;

// Development tool: runs the pipeline on one file without a Jellyfin server.
var useGpu = !args.Contains("--cpu");
args = args.Where(arg => arg != "--cpu").ToArray();
var trickplay = args.FirstOrDefault(arg => arg.StartsWith("--trickplay=", StringComparison.Ordinal))?["--trickplay=".Length..];
args = args.Where(arg => !arg.StartsWith("--trickplay=", StringComparison.Ordinal)).ToArray();
if (args.Length < 3)
{
    Console.Error.WriteLine("Usage: xray <video> <portraits-folder> <models-folder> [output-folder] [--cpu] [--trickplay=<folder of 320 px, 10x10, 10 s sheets>]");
    Console.Error.WriteLine("Uses an Intel GPU on Linux when there is one; --cpu turns that off.");
    Console.Error.WriteLine("Portraits are named after the person. Prefix with a number for billing order: \"01 Cary Grant.jpg\".");
    return 2;
}

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancellation.Cancel();
};

var logger = new ConsoleLogger();
using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
var models = await new ModelStore(args[2], http, logger).EnsureAsync(cancellation.Token);
string[] imageTypes = [".jpg", ".jpeg", ".png", ".webp"];
var cast = Directory.GetFiles(args[1])
    .Where(path => imageTypes.Contains(Path.GetExtension(path).ToLowerInvariant()))
    .Order(StringComparer.Ordinal)
    .Select(path => new CastMember(Path.GetFileNameWithoutExtension(path).TrimStart("0123456789 ".ToCharArray()), null, null, null, [path]))
    .ToList();

var renderNode = useGpu && Directory.Exists("/dev/dri") ? Directory.GetFiles("/dev/dri", "renderD*").Order().FirstOrDefault() : null;

// On a Mac, XRAY_COREML=<units>,<format> chooses how, for example CPUAndGPU,NeuralNetwork.
var coreml = (useGpu && OperatingSystem.IsMacOS() ? Environment.GetEnvironmentVariable("XRAY_COREML") ?? "ALL,MLProgram" : null)?.Split(',');
using var analyzer = (renderNode is null ? null : OnnxFaceAnalyzer.TryCreateOnGpu(models, OpenVINOEp.GetLibraryPath(), logger, Environment.ProcessorCount))
    ?? (coreml is null ? null : OnnxFaceAnalyzer.TryCreateOnCoreML(models, Path.Combine(args[2], "coreml"), logger, Environment.ProcessorCount, coreml[0], coreml[1]))
    ?? new OnnxFaceAnalyzer(models, Environment.ProcessorCount);
var pipeline = new XRayPipeline(analyzer, new FfmpegOptions { VaapiDevice = renderNode }, logger);
var started = Stopwatch.GetTimestamp();
var request = new AnalysisRequest(args[0], cast, [], args.Length > 3 ? Path.Combine(args[3], "progress.bin") : null);
var document = trickplay is null
    ? await pipeline.AnalyzeAsync(request, null, cancellation.Token)
    : await pipeline.PreviewAsync(request, ReadTrickplay(trickplay), null, cancellation.Token);

logger.LogInformation("Analysed in {Seconds:F1} s", Stopwatch.GetElapsedTime(started).TotalSeconds);

foreach (var cluster in document.Clusters)
{
    var name = cluster.PersonId is { } id ? document.People[id].Name : "?";
    Console.WriteLine(string.Create(
        CultureInfo.InvariantCulture,
        $"#{cluster.Id,-3} {name,-20} similarity {cluster.Similarity:F2}  confidence {cluster.Confidence:F2}  {cluster.Appearances.Sum(a => a.Duration),6:F1}s  best at {cluster.Thumbnails[0].Time:F1}s"));
}

if (args.Length > 3)
{
    Directory.CreateDirectory(args[3]);
    var json = JsonSerializer.Serialize(document, XRayDocument.JsonOptions);
    await File.WriteAllTextAsync(Path.Combine(args[3], "xray.json"), json, cancellation.Token);
    var report = Path.Combine(args[3], "report.html");
    await File.WriteAllTextAsync(report, await HtmlReport.CreateAsync(args[0], document, cancellation.Token), cancellation.Token);
    Console.WriteLine($"Report: {Path.GetFullPath(report)}");
}

return 0;

static ThumbnailSheets ReadTrickplay(string folder)
{
    const int Width = 320;
    const int Side = 10;
    var files = Directory.GetFiles(folder, "*.jpg").OrderBy(path => int.Parse(Path.GetFileNameWithoutExtension(path), CultureInfo.InvariantCulture)).ToList();
    return new ThumbnailSheets(files, Width, ImageLoader.Load(files[0], int.MaxValue)!.Height / Side, Side, Side, files.Count * Side * Side, 10);
}

internal sealed class ConsoleLogger : ILogger
{
    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        => Console.Error.WriteLine($"[{DateTime.Now:HH:mm:ss}] {logLevel}: {formatter(state, exception)}");
}
