using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.ML.OnnxRuntime;
using XRay.Core;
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

        Separation("as computed", voiceSamples);
        if (!args.Contains("--no-centre"))
        {
            voiceSamples = Centre(voiceSamples);
            Separation("centred on the title's average", voiceSamples);
        }

        if (args.Contains("--enroll"))
        {
            Enroll(voiceSamples, faces, Option("similarity"));
            return 0;
        }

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

    /// <summary>
    /// What all voices in a title share (recording, room, music) is taken away, leaving what tells them apart.
    /// </summary>
    private static IReadOnlyList<VoiceSample> Centre(IReadOnlyList<VoiceSample> samples)
    {
        var mean = new float[samples[0].Embedding.Length];
        foreach (var sample in samples)
        {
            VectorMath.AddScaled(mean, sample.Embedding, 1f / samples.Count);
        }

        return samples.Select(s =>
        {
            var centred = (float[])s.Embedding.Clone();
            VectorMath.AddScaled(centred, mean, -1);
            VectorMath.Normalize(centred);
            return s with { Embedding = centred };
        }).ToList();
    }

    /// <summary>Neighbouring windows of one stretch of speech are nearly always one voice; random pairs rarely are.</summary>
    private static void Separation(string label, IReadOnlyList<VoiceSample> samples)
    {
        var neighbours = new List<float>();
        for (var i = 1; i < samples.Count; i++)
        {
            if (samples[i].Time.Start - samples[i - 1].Time.Start < 1.0)
            {
                neighbours.Add(VectorMath.Dot(samples[i].Embedding, samples[i - 1].Embedding));
            }
        }

        var random = new Random(1);
        var pairs = Enumerable.Range(0, 5000).Select(_ => VectorMath.Dot(samples[random.Next(samples.Count)].Embedding, samples[random.Next(samples.Count)].Embedding)).ToList();
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"Fingerprints {label}: neighbours {neighbours.Average():F2} (n={neighbours.Count}), random pairs {pairs.Average():F2}, random pairs above 0.5: {pairs.Count(p => p > 0.5) / (double)pairs.Count:P0}, neighbours above 0.5: {neighbours.Count(p => p > 0.5) / (double)neighbours.Count:P0}"));
    }

    /// <summary>Learns voices from the faces and reports how much they name, and whether each half of the title agrees.</summary>
    private static void Enroll(IReadOnlyList<VoiceSample> samples, XRayDocument faces, string? similarities)
    {
        string Name(int? id) => id is { } p ? faces.People[p].Name : "-";
        var probe = new VoiceEnroller();
        var onScreen = probe.OnScreen(samples, faces);
        var voices = probe.Learn(samples, onScreen);
        Console.WriteLine($"Samples with one named face on screen: {onScreen.Count(o => o.Count == 1)}, with several: {onScreen.Count(o => o.Count > 1)}, with none: {onScreen.Count(o => o.Count == 0)}");
        foreach (var voice in voices)
        {
            var closest = voices.Where(v => v != voice).Select(v => (v.PersonId, Similarity: VectorMath.Dot(v.Embedding, voice.Embedding))).OrderByDescending(x => x.Similarity).FirstOrDefault();
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  {Name(voice.PersonId),-22} learned from {voice.Kept} of {voice.Seeds} samples; closest other voice {Name(closest.PersonId)} at {closest.Similarity:F2}"));
        }

        var half = faces.Duration / 2;
        var firstIndexes = Enumerable.Range(0, samples.Count).Where(i => samples[i].Time.Start < half).ToList();
        var secondIndexes = Enumerable.Range(0, samples.Count).Where(i => samples[i].Time.Start >= half).ToList();
        var fromFirst = probe.Learn(firstIndexes.Select(i => samples[i]).ToList(), firstIndexes.Select(i => onScreen[i]).ToList());
        var fromSecond = probe.Learn(secondIndexes.Select(i => samples[i]).ToList(), secondIndexes.Select(i => onScreen[i]).ToList());
        var total = samples.Sum(s => s.Time.Duration);
        foreach (var threshold in (similarities ?? "0.35,0.4,0.45,0.5,0.55").Split(',').Select(t => float.Parse(t, CultureInfo.InvariantCulture)))
        {
            var enroller = new VoiceEnroller { MinSimilarity = threshold };
            var assigned = enroller.Assign(samples, voices);
            var named = assigned.Where(a => a.PersonId is not null).ToList();
            var unseen = assigned.Select((a, i) => (a, i)).Where(x => x.a.PersonId is { } p && !onScreen[x.i].Contains(p)).Sum(x => x.a.Sample.Time.Duration);

            // Each half's voices name the whole title; where both name a sample, they should name the same person.
            var a1 = enroller.Assign(samples, fromFirst);
            var a2 = enroller.Assign(samples, fromSecond);
            int both = 0, same = 0;
            for (var i = 0; i < samples.Count; i++)
            {
                if (a1[i].PersonId is { } x && a2[i].PersonId is { } y)
                {
                    both++;
                    same += x == y ? 1 : 0;
                }
            }

            Console.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"similarity {threshold:F2}: named {named.Sum(a => a.Sample.Time.Duration) / total:P0} of speech, {unseen:F0} s of it without that face on screen; halves agree on {same} of {both} samples ({(both > 0 ? same / (double)both : 0):P0})"));
            if (threshold == 0.45f)
            {
                foreach (var person in named.GroupBy(a => a.PersonId!.Value).OrderByDescending(g => g.Count()))
                {
                    Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"    {Name(person.Key),-22} {person.Sum(a => a.Sample.Time.Duration),6:F0} s"));
                }
            }
        }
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
