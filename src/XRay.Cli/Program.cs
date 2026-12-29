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
var dumpSamples = Option("dump-samples");
var embedLines = Option("embed-lines");
var voiceModel = Option("voice-model");
var mix = Option("mix");
var explainFaces = args.Contains("--explain-faces");
var noReport = args.Contains("--no-report");
args = args.Where(arg => arg != "--no-report").ToArray();
args = args.Where(arg => arg != "--explain-faces").ToArray();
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
if (embedLines is not null && voiceModels is not null)
{
    // Development: one fingerprint per line of "start end label", each line embedded whole, written as
    // "start end label base64(float32[])". --mix=centre (default) or downmix; --voice-model picks the model file.
    var sourceTrack = AudioReader.Choose(await AudioReader.ListTracksAsync(ffmpeg, args[0], cancellation.Token), language)!;
    // One channel claimed makes the filter pass through, and ffmpeg's own downmix keeps every channel.
    var lines = await File.ReadAllLinesAsync(embedLines, cancellation.Token);
    var needed = lines.Select(l => double.Parse(l.Split(' ')[1], CultureInfo.InvariantCulture)).DefaultIfEmpty(0).Max() + 1;
    var pcm = await AudioReader.ReadAsync(ffmpeg, args[0], mix == "downmix" ? sourceTrack with { Channels = 1 } : sourceTrack, needed, cancellation.Token);
    using var sessionOptions = new Microsoft.ML.OnnxRuntime.SessionOptions { IntraOpNumThreads = Environment.ProcessorCount };
    // A bare file name is in the models folder; anything with a folder in it is a path of its own.
    var modelPath = voiceModel is null ? Path.Join(voiceModels, "campplus_sv_en_voxceleb_16k.onnx")
        : Path.GetFileName(voiceModel) == voiceModel ? Path.Join(voiceModels, voiceModel)
        : voiceModel;
    using var embedder = new VoiceEmbedder(modelPath, sessionOptions);
    var written = new List<string>();
    foreach (var line in lines)
    {
        var parts = line.Split(' ');
        var from = (int)(double.Parse(parts[0], CultureInfo.InvariantCulture) * 16000);
        var to = Math.Min(pcm.Length, (int)(double.Parse(parts[1], CultureInfo.InvariantCulture) * 16000));
        if (to - from < 8000)
        {
            continue;
        }

        var floats = new float[to - from];
        AudioReader.ToFloat(pcm.AsSpan(from, to - from), floats);
        var embedding = embedder.EmbedOne(floats);
        written.Add(line + " " + Convert.ToBase64String(System.Runtime.InteropServices.MemoryMarshal.AsBytes(embedding.AsSpan())));
    }

    await File.WriteAllLinesAsync(embedLines + "." + Path.GetFileName(voiceModel ?? "campplus") + "." + (mix ?? "centre") + ".out", written, cancellation.Token);
    Console.WriteLine($"{written.Count} lines embedded");
    return 0;
}

if (dumpSamples is not null && voices is not null && audio is not null && addVoicesTo is not null)
{
    // Development: every voice fingerprint, not centred, one line each: start end base64(float32[]).
    var faces = JsonSerializer.Deserialize<XRayDocument>(await File.ReadAllTextAsync(addVoicesTo, cancellation.Token), XRayDocument.JsonOptions)!;
    var sound = await AudioReader.ReadAsync(ffmpeg, args[0], audio, faces.Duration, cancellation.Token);
    var (samples, _) = await voices.ListenAsync(sound, null, cancellation.Token);
    await File.WriteAllLinesAsync(
        dumpSamples,
        samples.Select(s => string.Create(CultureInfo.InvariantCulture, $"{s.Time.Start:F3} {s.Time.End:F3} {Convert.ToBase64String(System.Runtime.InteropServices.MemoryMarshal.AsBytes(s.Embedding.AsSpan()))}")),
        cancellation.Token);
    Console.WriteLine($"{samples.Count} samples written to {dumpSamples}");
    return 0;
}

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
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  face #{face.ClusterId} named {document.People[face.PersonId].Name} by voice ({face.Share:P0}){(face.Costume ? ", as a costume" : "")}"));
    }
}

if (explainFaces && document.Voices is { } voicesHeard)
{
    ExplainFaces(document, voicesHeard);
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
    if (noReport)
    {
        await File.WriteAllTextAsync(Path.Combine(args[3], "xray.json"), JsonSerializer.Serialize(document, XRayDocument.JsonOptions), cancellation.Token);
        return 0;
    }

    var json = JsonSerializer.Serialize(document, XRayDocument.JsonOptions);
    await File.WriteAllTextAsync(Path.Combine(args[3], "xray.json"), json, cancellation.Token);
    var report = Path.Combine(args[3], "report.html");
    await File.WriteAllTextAsync(report, await HtmlReport.CreateAsync(args[0], document, cancellation.Token), cancellation.Token);
    Console.WriteLine($"Report: {Path.GetFullPath(report)}");
}

return 0;

// For masked characters: whose voice is heard while each unnamed face is on screen and that person's own face is not,
// with no check of what the face looks like.
static void ExplainFaces(XRayDocument document, XRayVoices voices)
{
    static double Overlap(IReadOnlyList<TimeRange> a, IReadOnlyList<TimeRange> b)
        => a.Sum(x => b.Sum(y => Math.Max(0, Math.Min(x.End, y.End) - Math.Max(x.Start, y.Start))));

    var shown = document.Clusters.Where(c => c.IsShown(0.5)).ToList();
    var faces = shown.GroupBy(c => c.PersonId!.Value).ToDictionary(g => g.Key, g => TimeRange.Merge(g.SelectMany(c => c.Appearances), 1e-6));
    var speech = TimeRange.Merge(voices.Segments.Select(s => new TimeRange(s.Start, s.End)), 1e-6);
    var byPerson = voices.Segments.Where(s => s.PersonId is not null).GroupBy(s => s.PersonId!.Value)
        .ToDictionary(g => g.Key, g => TimeRange.Merge(g.Select(s => new TimeRange(s.Start, s.End)), 1e-6));
    Console.WriteLine("Unnamed faces and the voices heard with them (owner's face not on screen):");
    foreach (var cluster in document.Clusters.Where(c => !c.IsShown(0.5)).OrderByDescending(c => c.Appearances.Sum(a => a.Duration)).Take(15))
    {
        var seen = TimeRange.Merge(cluster.Appearances, 1e-6);
        var heard = Overlap(seen, speech);
        var ranked = byPerson.Select(p =>
            {
                var own = faces.GetValueOrDefault(p.Key) ?? [];
                var time = Overlap(seen, p.Value) - Overlap(TimeRange.Merge(seen.SelectMany(r => own.Where(o => o.Start < r.End && o.End > r.Start)
                    .Select(o => new TimeRange(Math.Max(r.Start, o.Start), Math.Min(r.End, o.End)))), 1e-6), p.Value);
                return (Person: p.Key, Time: time);
            })
            .Where(x => x.Time > 0.5).OrderByDescending(x => x.Time).Take(3).ToList();
        var look = cluster.Signature is null ? "" : string.Join(", ", shown.Where(c => c.Signature is not null)
            .GroupBy(c => c.PersonId!.Value)
            .Select(g => (g.Key, Like: g.Max(c => Dot(XRay.Core.Labelling.FaceSignature.ToVector(cluster.Signature), XRay.Core.Labelling.FaceSignature.ToVector(c.Signature!)))))
            .OrderByDescending(x => x.Like).Take(2).Select(x => string.Create(CultureInfo.InvariantCulture, $"{document.People[x.Key].Name} {x.Like:F2}")));
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"  #{cluster.Id,-4} seen {seen.Sum(r => r.Duration),5:F0} s, speech heard {heard,4:F0} s: {string.Join(", ", ranked.Select(x => $"{document.People[x.Person].Name} {x.Time:F0} s ({x.Time / Math.Max(1, heard):P0})"))} | looks like {look}"));
    }

    static float Dot(float[] a, float[] b)
    {
        var sum = 0f;
        for (var i = 0; i < a.Length; i++)
        {
            sum += a[i] * b[i];
        }

        return sum;
    }
}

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
