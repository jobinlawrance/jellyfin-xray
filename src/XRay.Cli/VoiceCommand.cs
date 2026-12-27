using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.ML.OnnxRuntime;
using XRay.Core.Media;
using XRay.Core.Models;
using XRay.Core.Voice;

namespace XRay.Cli;

/// <summary>Prototype: names the voices in a title from an existing face result, reading only the audio.</summary>
internal static class VoiceCommand
{
    public static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken)
    {
        string? Option(string name) => args.FirstOrDefault(a => a.StartsWith("--" + name + "=", StringComparison.Ordinal))?[(name.Length + 3)..];
        var positional = args.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToArray();
        if (positional.Length < 3)
        {
            Console.Error.WriteLine("Usage: xray voice <video> <xray.json> <voice-models-folder> [output-folder] [--audio=N] [--language=en] [--model=file.onnx] [--similarity=0.5]");
            return 2;
        }

        var (video, resultPath, modelFolder) = (positional[0], positional[1], positional[2]);
        var output = positional.Length > 3 ? positional[3] : null;
        var faces = JsonSerializer.Deserialize<XRayDocument>(await File.ReadAllTextAsync(resultPath, cancellationToken), XRayDocument.JsonOptions)!;
        var ffmpeg = new FfmpegOptions();
        var clock = Stopwatch.StartNew();

        var tracks = await AudioReader.ListTracksAsync(ffmpeg, video, cancellationToken);
        var track = Option("audio") is { } index ? tracks[int.Parse(index, CultureInfo.InvariantCulture)] : AudioReader.Choose(tracks, Option("language"));
        if (track is null)
        {
            Console.Error.WriteLine("No audio.");
            return 1;
        }

        Console.WriteLine($"Audio track {track.Index}: {track.Channels} channels ({track.Layout}), language {track.Language ?? "?"}");
        var samples = await AudioReader.ReadAsync(ffmpeg, video, track, cancellationToken);
        Console.WriteLine($"Decoded {samples.Length / (double)AudioReader.SampleRate:F0} s of audio in {clock.Elapsed.TotalSeconds:F1} s");

        using var options = new SessionOptions { IntraOpNumThreads = Environment.ProcessorCount };
        options.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
        using var detector = new SpeechDetector(Path.Combine(modelFolder, "silero_vad.onnx"), options);
        clock.Restart();
        var speech = detector.Detect(samples, cancellationToken);
        Console.WriteLine($"Speech: {speech.Count} stretches, {speech.Sum(r => r.Duration):F0} s, found in {clock.Elapsed.TotalSeconds:F1} s");

        var model = Option("model") ?? "3dspeaker_speech_campplus_sv_en_voxceleb_16k.onnx";
        using var embedder = new VoiceEmbedder(Path.Combine(modelFolder, model), options);
        clock.Restart();
        var voiceSamples = embedder.Embed(samples, speech, cancellationToken);
        Console.WriteLine($"Voice fingerprints: {voiceSamples.Count} with {model}, in {clock.Elapsed.TotalSeconds:F1} s");

        // Several thresholds can be compared in one run; the last one gets the full table and the report.
        var thresholds = (Option("similarity") ?? "0.5").Split(',').Select(t => float.Parse(t, CultureInfo.InvariantCulture)).ToList();
        var labeller = new VoiceLabeller();
        foreach (var threshold in thresholds.SkipLast(1))
        {
            var trial = new VoiceClusterer { MinSimilarity = threshold }.Cluster(voiceSamples);
            var trialMatches = labeller.Label(trial, faces);
            var named = trialMatches.Where(m => m.PersonId is not null).ToList();
            Console.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"similarity {threshold:F2}: {trial.Count} groups, {trial.Count(v => v.SpeakingTime >= 4)} of 4 s or more; named {named.Sum(m => m.Cluster.SpeakingTime):F0} of {trial.Sum(v => v.SpeakingTime):F0} s; {named.Count} named groups for {named.Select(m => m.PersonId).Distinct().Count()} people; unseen {named.Sum(m => m.Unseen):F0} s"));
        }

        clock.Restart();
        var similarity = thresholds[^1];
        var voices = new VoiceClusterer { MinSimilarity = similarity }.Cluster(voiceSamples);
        Console.WriteLine($"Voices at {similarity}: {voices.Count} groups ({voices.Count(v => v.SpeakingTime >= 4)} heard for 4 s or more), clustered in {clock.Elapsed.TotalSeconds:F1} s");

        var matches = labeller.Label(voices, faces);

        // Name each voice again from each half of the title alone: a real match should hold in both.
        var half = faces.Duration / 2;
        VoiceCluster? Part(VoiceCluster voice, bool first)
            => voice.Samples.Where(s => (s.Time.Start < half) == first).ToList() is { Count: > 0 } part ? new VoiceCluster(part) : null;
        int? NameFrom(VoiceCluster? part)
            => part is null ? null : labeller.Label([part], faces)[0].PersonId;
        string Name(int? id) => id is { } p ? faces.People[p].Name : "-";

        var namedTime = matches.Where(m => m.PersonId is not null).Sum(m => m.Cluster.SpeakingTime);
        var totalTime = voices.Sum(v => v.SpeakingTime);
        int agree = 0, disagree = 0;
        Console.WriteLine();
        Console.WriteLine("  #  speaks   name                  share  lift  next   unseen  1st half / 2nd half");
        for (var i = 0; i < matches.Count; i++)
        {
            var m = matches[i];
            if (m.Cluster.SpeakingTime < 4 || i >= 30)
            {
                continue;
            }

            var (a, b) = (NameFrom(Part(m.Cluster, true)), NameFrom(Part(m.Cluster, false)));
            if (a is not null && b is not null)
            {
                _ = a == b ? agree++ : disagree++;
            }

            Console.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"{i,3}  {m.Cluster.SpeakingTime,6:F0}s  {Name(m.PersonId),-20}  {m.Share,5:F2}  {m.Lift,4:F1}  {m.RunnerUp,5:F2}  {m.Unseen,5:F0}s  {Name(a)} / {Name(b)}"));
        }

        Console.WriteLine();
        Console.WriteLine($"Named {namedTime:F0} of {totalTime:F0} s of speech ({namedTime / Math.Max(totalTime, 1):P0}); halves agree on {agree} voices, disagree on {disagree}");
        foreach (var person in matches.Where(m => m.PersonId is not null).GroupBy(m => m.PersonId!.Value))
        {
            Console.WriteLine($"  {Name(person.Key),-22} {person.Count()} voice group(s), {person.Sum(m => m.Cluster.SpeakingTime),5:F0} s, {person.Sum(m => m.Unseen),5:F0} s of it with their face not on screen");
        }

        if (output is not null)
        {
            await WriteReportAsync(output, samples, matches, faces, cancellationToken);
        }

        return 0;
    }

    private static async Task WriteReportAsync(string folder, float[] samples, IReadOnlyList<VoiceMatch> matches, XRayDocument faces, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.Combine(folder, "clips"));
        var html = new StringBuilder("<!DOCTYPE html><meta charset=utf-8><title>Voices</title><style>body{font:14px system-ui;margin:2em}td{padding:4px 10px;vertical-align:middle}</style><table>");
        html.Append("<tr><th>#</th><th>Speaks</th><th>Matched to</th><th>Share</th><th>Samples</th></tr>");
        for (var i = 0; i < matches.Count; i++)
        {
            var m = matches[i];
            if (m.Cluster.SpeakingTime < 4)
            {
                continue;
            }

            html.Append(CultureInfo.InvariantCulture, $"<tr><td>{i}</td><td>{m.Cluster.SpeakingTime:F0} s</td><td>{WebUtility.HtmlEncode(m.PersonId is { } p ? faces.People[p].Name : "?")}</td><td>{m.Share:F2}</td><td>");
            var n = 0;
            foreach (var sample in m.Cluster.Typical(3).OrderBy(s => s.Time.Start))
            {
                var name = $"clips/voice{i}-{n++}.wav";
                await WriteWavAsync(Path.Combine(folder, name), samples, sample.Time, cancellationToken);
                html.Append(CultureInfo.InvariantCulture, $"<div>{TimeSpan.FromSeconds(sample.Time.Start):h\\:mm\\:ss} <audio controls preload=none src=\"{name}\"></audio></div>");
            }

            html.Append("</td></tr>");
        }

        html.Append("</table>");
        await File.WriteAllTextAsync(Path.Combine(folder, "voices.html"), html.ToString(), cancellationToken);
        Console.WriteLine($"Report: {Path.GetFullPath(Path.Combine(folder, "voices.html"))}");
    }

    private static async Task WriteWavAsync(string path, float[] samples, TimeRange range, CancellationToken cancellationToken)
    {
        var first = (int)(range.Start * AudioReader.SampleRate);
        var count = Math.Min(samples.Length - first, (int)(range.Duration * AudioReader.SampleRate));
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true))
        {
            writer.Write("RIFF"u8);
            writer.Write(36 + (count * 2));
            writer.Write("WAVEfmt "u8);
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)1);
            writer.Write(AudioReader.SampleRate);
            writer.Write(AudioReader.SampleRate * 2);
            writer.Write((short)2);
            writer.Write((short)16);
            writer.Write("data"u8);
            writer.Write(count * 2);
            for (var i = 0; i < count; i++)
            {
                writer.Write((short)Math.Clamp(samples[first + i] * 32767f, short.MinValue, short.MaxValue));
            }
        }

        await File.WriteAllBytesAsync(path, stream.ToArray(), cancellationToken);
    }
}
