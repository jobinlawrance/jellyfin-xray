using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using XRay.Core.Models;

namespace XRay.Cli;

/// <summary>A self-contained page for checking results by eye: face crops and a timeline for every cluster.</summary>
internal static class HtmlReport
{
    private const double ShownConfidence = 0.4;

    private const string Style = """
        body{font:15px system-ui;margin:24px;background:#16181c;color:#e8e8e8}
        section{border-top:1px solid #3a3d44;padding:12px 0}
        h2{font-size:17px;margin:0 0 8px} small{color:#a5a9b2;font-weight:400}
        figure{display:inline-block;margin:0 8px 0 0;text-align:center;font-size:12px;color:#a5a9b2}
        img{height:110px;border-radius:4px;display:block}
        .bar{position:relative;height:12px;background:#2a2d33;margin-top:8px;border-radius:2px}
        .bar i{position:absolute;height:100%;min-width:2px;background:#4da3ff} .hidden .bar i{background:#777}
        """;

    public static async Task<string> CreateAsync(string mediaPath, XRayDocument document, CancellationToken cancellationToken)
    {
        var html = new StringBuilder("<!doctype html><meta charset=utf-8><title>X-Ray report</title><style>")
            .Append(Style)
            .Append("</style><h1>")
            .Append(WebUtility.HtmlEncode(Path.GetFileName(mediaPath)))
            .Append("</h1><h2>Scenes</h2><p>What viewers would see: everyone in the scene, until shortly after they leave.</p>");
        await AppendScenesAsync(html, mediaPath, document, cancellationToken);
        html.Append("<h2>People</h2><p>Every picture in a row should be the same person. Grey rows would be hidden from viewers.</p>");

        foreach (var cluster in document.Clusters)
        {
            var shown = cluster.PersonId is not null && cluster.Confidence >= ShownConfidence;
            var name = cluster.PersonId is { } id ? document.People[id].Name : "Unidentified";
            html.Append(CultureInfo.InvariantCulture, $"<section class={(shown ? "shown" : "hidden")}><h2>{WebUtility.HtmlEncode(name)} ");
            html.Append(CultureInfo.InvariantCulture, $"<small>#{cluster.Id}, on screen {cluster.Appearances.Sum(a => a.Duration):F0} s, ");
            html.Append(CultureInfo.InvariantCulture, $"similarity {cluster.Similarity:F2}, confidence {cluster.Confidence:F2}</small></h2>");

            foreach (var crops in cluster.Thumbnails.Chunk(4))
            {
                var images = await Task.WhenAll(crops.Select(c => CropAsync(mediaPath, c, cancellationToken)));
                foreach (var (crop, image) in crops.Zip(images))
                {
                    AppendFigure(html, image, crop.Time);
                }
            }

            html.Append("<div class=bar>");
            foreach (var range in cluster.Appearances)
            {
                html.Append(
                    CultureInfo.InvariantCulture,
                    $"<i style=\"left:{100 * range.Start / document.Duration:F3}%;width:{100 * range.Duration / document.Duration:F3}%\"></i>");
            }

            html.Append("</div></section>");
        }

        return html.ToString();
    }

    private static async Task AppendScenesAsync(StringBuilder html, string mediaPath, XRayDocument document, CancellationToken cancellationToken)
    {
        const int Pictures = 4;
        foreach (var scene in Timeline.Build(document, ShownConfidence))
        {
            var names = string.Join(", ", scene.People.Select(id => document.People[id].Name));
            html.Append(CultureInfo.InvariantCulture, $"<section><h2>{WebUtility.HtmlEncode(names)} <small>{Clock(scene.Start)} to {Clock(scene.End)}</small></h2>");
            var times = Enumerable.Range(0, Pictures).Select(i => scene.Start + ((scene.End - scene.Start) * (i + 0.5) / Pictures)).ToList();
            var images = await Task.WhenAll(times.Select(time => GrabAsync(mediaPath, time, "scale=-2:110", cancellationToken)));
            foreach (var (time, image) in times.Zip(images))
            {
                AppendFigure(html, image, time);
            }

            html.Append("</section>");
        }
    }

    private static void AppendFigure(StringBuilder html, byte[] image, double time)
        => html.Append(CultureInfo.InvariantCulture, $"<figure><img src=\"data:image/jpeg;base64,{Convert.ToBase64String(image)}\">{Clock(time)}</figure>");

    private static string Clock(double seconds) => TimeSpan.FromSeconds(seconds).ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture);

    private static Task<byte[]> CropAsync(string mediaPath, XRayThumbnail crop, CancellationToken cancellationToken)
    {
        // Widen the box by 30% on each side so hair and chin are visible.
        var left = Math.Max(0, crop.Left - (crop.Width * 0.3));
        var top = Math.Max(0, crop.Top - (crop.Height * 0.3));
        var width = Math.Min(1 - left, crop.Width * 1.6);
        var height = Math.Min(1 - top, crop.Height * 1.6);
        var filter = string.Create(
            CultureInfo.InvariantCulture,
            $"crop=iw*{width:F4}:ih*{height:F4}:iw*{left:F4}:ih*{top:F4},scale=-2:160");
        return GrabAsync(mediaPath, crop.Time, filter, cancellationToken);
    }

    private static async Task<byte[]> GrabAsync(string mediaPath, double time, string filter, CancellationToken cancellationToken)
    {
        var info = new ProcessStartInfo("ffmpeg") { RedirectStandardOutput = true };
        string[] arguments =
        [
            "-nostdin", "-v", "error", "-ss", time.ToString(CultureInfo.InvariantCulture), "-i", "file:" + mediaPath,
            "-map", "0:V:0", "-frames:v", "1", "-vf", filter, "-f", "mjpeg", "-"
        ];
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        using var process = Process.Start(info)!;
        using var output = new MemoryStream();
        await process.StandardOutput.BaseStream.CopyToAsync(output, cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        return output.ToArray();
    }
}
