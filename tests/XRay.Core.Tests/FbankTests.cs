using XRay.Core.Voice;
using Xunit;

namespace XRay.Core.Tests;

public sealed class FbankTests
{
    /// <summary>Expected values from kaldi-native-fbank 1.x with dither 0 and 80 bins, less each bin's mean.</summary>
    [Theory]
    [InlineData(0, 0, -1.1046199798583984)]
    [InlineData(0, 10, 0.0014023780822753906)]
    [InlineData(3, 40, 0.027370452880859375)]
    [InlineData(10, 79, -9.5367431640625e-07)]
    [InlineData(22, 5, 0.0341796875)]
    [InlineData(15, 60, 0.09656333923339844)]
    public void MatchesKaldi(int frame, int bin, double expected)
    {
        var samples = new float[4000];
        for (var n = 0; n < samples.Length; n++)
        {
            samples[n] = (float)((0.3 * Math.Sin(2 * Math.PI * 440 * n / 16000))
                + (0.2 * Math.Sin((2 * Math.PI * 1234.5 * n / 16000) + 0.3))
                + (0.05 * Math.Sin(2 * Math.PI * 5000 * n / 16000)));
        }

        var fbank = new Fbank();
        var features = fbank.Compute(samples);

        Assert.Equal(23 * 80, features.Length);
        Assert.Equal(expected, features[(frame * 80) + bin], 2e-3);
    }
}
