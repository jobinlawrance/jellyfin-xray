using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using XRay.Core.Imaging;

namespace XRay.Core.Media;

/// <summary>Decodes a title once and yields exactly the frames in a <see cref="SamplePlan"/>.</summary>
public sealed class FrameSampler(FfmpegOptions options)
{
    /// <summary>Yields planned frames in order. A truncated file may end early; that is not an error.</summary>
    public async IAsyncEnumerable<(SamplePoint Point, RgbFrame Frame)> ReadAsync(
        string mediaPath,
        SamplePlan plan,
        int width,
        int height,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (plan.Points.Count == 0)
        {
            yield break;
        }

        // Thousands of frame numbers would overflow the command line, so the filter goes in a file.
        var filterPath = Path.Combine(Path.GetTempPath(), $"xray-{Guid.NewGuid():N}.filter");
        try
        {
            await File.WriteAllTextAsync(filterPath, BuildFilter(plan, options.ScaleFilter(width, height, "area")), cancellationToken).ConfigureAwait(false);
            var arguments = FfmpegProcess.DecodeArguments(options, mediaPath);
            arguments.AddRange(["-/filter:v", filterPath, "-fps_mode", "passthrough"]);
            arguments.AddRange(["-frames:v", plan.Points.Count.ToString(CultureInfo.InvariantCulture)]);
            arguments.AddRange(["-pix_fmt", "rgb24", "-f", "rawvideo", "-"]);

            await using var process = FfmpegProcess.Start(options.FfmpegPath, arguments);
            var completed = true;
            foreach (var point in plan.Points)
            {
                var pixels = new byte[width * height * 3];
                var read = await process.Binary.ReadAtLeastAsync(pixels, pixels.Length, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
                if (read < pixels.Length)
                {
                    completed = false;
                    break;
                }

                yield return (point, new RgbFrame(width, height, pixels, point.Time));
            }

            if (!completed)
            {
                // Distinguishes a short file (exit code 0) from a decode failure.
                await process.EnsureSuccessAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            File.Delete(filterPath);
        }
    }

    internal static string BuildFilter(SamplePlan plan, string scaleFilter)
    {
        var expression = new StringBuilder();
        AppendSearch(expression, plan.Points, 0, plan.Points.Count);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"fps={SamplePlan.GridRate}:start_time=0:round=near,select='{expression}',{scaleFilter},setsar=1");
    }

    /// <summary>Emits a binary search over frame numbers, so each frame costs log(n) comparisons rather than n.</summary>
    private static void AppendSearch(StringBuilder builder, IReadOnlyList<SamplePoint> points, int start, int end)
    {
        if (end - start == 1)
        {
            builder.Append(CultureInfo.InvariantCulture, $"eq(n,{points[start].GridIndex})");
            return;
        }

        var middle = (start + end) / 2;
        builder.Append(CultureInfo.InvariantCulture, $"if(lt(n,{points[middle].GridIndex}),");
        AppendSearch(builder, points, start, middle);
        builder.Append(',');
        AppendSearch(builder, points, middle, end);
        builder.Append(')');
    }
}
