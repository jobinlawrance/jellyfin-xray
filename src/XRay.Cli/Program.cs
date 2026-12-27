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
using XRay.Core.Voice;

// Development tool: runs the pipeline on one file without a Jellyfin server.
var useGpu = !args.Contains("--cpu");
args = args.Where(arg => arg != "--cpu").ToArray();
var trickplay = args.FirstOrDefault(arg => arg.StartsWith("--trickplay=", StringComparison.Ordinal))?["--trickplay=".Length..];
args = args.Where(arg => !arg.StartsWith("--trickplay=", StringComparison.Ordinal)).ToArray();
string? Option(string name)
{
    var value = args.FirstOrDefault(arg => arg.StartsWith("--" + name + "=", StringComparison.Ordinal))?[(name.Length + 3)..];
    args = args.Where(arg => !arg.StartsWith("--" + name + "=", StringComparison.Ordinal)).ToArray();
    return value;
}

var voiceModels = Option("voices");
var language = Option("language");
var addVoicesTo = Option("add-voices");
if (args.Length < 3)
{
    Console.Error.WriteLine("Usage: xray <video> <portraits-folder> <models-folder> [output-folder] [--cpu] [--trickplay=<folder of 320 px, 10x10, 10 s sheets>]");
    Console.Error.WriteLine("           [--voices=<voice-models-folder> [--language=en] [--add-voices=<xray.json made without voices>]]");
    Console.Error.WriteLine("Uses an Intel GPU on Linux when there is one; --cpu turns that off.");
    Console.Error.WriteLine("--voices listens for voices too (beta), in the original language's track if --language names it.");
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
var ffmpeg = new FfmpegOptions { VaapiDevice = renderNode };
using var voices = voiceModels is null ? null : new VoiceAnalyzer(await new VoiceModelStore(voiceModels, http, logger).EnsureAsync(cancellation.Token), Environment.ProcessorCount);
var pipeline = new XRayPipeline(analyzer, ffmpeg, logger) { Voices = voices };
var started = Stopwatch.GetTimestamp();
var audio = voices is null ? null : AudioReader.Choose(await AudioReader.ListTracksAsync(ffmpeg, args[0], cancellation.Token), language);
var request = new AnalysisRequest(args[0], cast, [], args.Length > 3 ? Path.Combine(args[3], "progress.bin") : null, Audio: audio);
XRayDocument document;
if (addVoicesTo is not null)
{
    var saved = JsonSerializer.Deserialize<XRayDocument>(await File.ReadAllTextAsync(addVoicesTo, cancellation.Token), XRayDocument.JsonOptions)!;
    document = await pipeline.AddVoicesAsync(saved, request, cancellation.Token);
}
else
{
    document = trickplay is null
        ? await pipeline.AddVoicesAsync(await pipeline.AnalyzeAsync(request, null, cancellation.Token), request, cancellation.Token)
        : await pipeline.PreviewAsync(request, ReadTrickplay(trickplay), null, cancellation.Token);
}

logger.LogInformation("Analysed in {Seconds:F1} s", Stopwatch.GetElapsedTime(started).TotalSeconds);

if (document.Voices is { } heard)
{
    Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Voices: track {heard.AudioTrack} ({heard.Language ?? "?"}), {heard.Speech:F0} s of speech"));
    foreach (var voice in heard.People)
    {
        var time = heard.Segments.Where(s => s.PersonId == voice.PersonId).Sum(s => s.End - s.Start);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  {document.People[voice.PersonId].Name,-24} learned from {voice.Seeds,4} samples, speaks {time,6:F0} s"));
    }

    var unnamed = heard.Segments.Where(s => s.PersonId is null).Sum(s => s.End - s.Start);
    Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  {"(nobody recognised)",-24} {unnamed,34:F0} s"));
    foreach (var face in heard.Faces)
    {
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  face #{face.ClusterId} named {document.People[face.PersonId].Name} by voice ({face.Share:P0})"));
    }
}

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
