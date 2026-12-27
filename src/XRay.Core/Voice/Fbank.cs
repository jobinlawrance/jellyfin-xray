namespace XRay.Core.Voice;

/// <summary>
/// Kaldi's log mel filterbank with its defaults (25 ms frames every 10 ms, Povey window, pre-emphasis 0.97, 512-point
/// FFT, 20 Hz to Nyquist, no dither), which is what the voice models were trained on.
/// </summary>
public sealed class Fbank
{
    private const int FrameLength = 400;
    private const int FrameShift = 160;
    private const int FftSize = 512;
    private const float Preemphasis = 0.97f;
    private readonly float[] _window = new float[FrameLength];
    private readonly (int First, float[] Weights)[] _bins;

    public Fbank(int bins = 80, int sampleRate = AudioReader.SampleRate)
    {
        Bins = bins;
        for (var i = 0; i < FrameLength; i++)
        {
            _window[i] = MathF.Pow(0.5f - (0.5f * MathF.Cos(2 * MathF.PI * i / (FrameLength - 1))), 0.85f);
        }

        static double Mel(double hz) => 1127.0 * Math.Log(1 + (hz / 700.0));
        var low = Mel(20);
        var high = Mel(sampleRate / 2.0);
        var delta = (high - low) / (bins + 1);
        _bins = new (int, float[])[bins];
        for (var b = 0; b < bins; b++)
        {
            var (left, centre, right) = (low + (b * delta), low + ((b + 1) * delta), low + ((b + 2) * delta));
            var weights = new float[FftSize / 2];
            int first = -1, last = -1;
            for (var i = 0; i < FftSize / 2; i++)
            {
                var mel = Mel(i * (double)sampleRate / FftSize);
                var weight = mel > left && mel <= centre ? (mel - left) / (centre - left)
                    : mel > centre && mel < right ? (right - mel) / (right - centre)
                    : 0;
                if (weight > 0)
                {
                    first = first < 0 ? i : first;
                    last = i;
                    weights[i] = (float)weight;
                }
            }

            _bins[b] = first < 0 ? (0, []) : (first, weights[first..(last + 1)]);
        }
    }

    public int Bins { get; }

    public static int FrameCount(int samples) => samples < FrameLength ? 0 : 1 + ((samples - FrameLength) / FrameShift);

    /// <summary>Features of <paramref name="samples"/> (in [-1, 1]), frame after frame, each mean-normalised over the stretch.</summary>
    public float[] Compute(ReadOnlySpan<float> samples)
    {
        var frames = FrameCount(samples.Length);
        var output = new float[frames * Bins];
        var real = new float[FftSize];
        var imaginary = new float[FftSize];
        var power = new float[FftSize / 2];
        for (var f = 0; f < frames; f++)
        {
            var frame = samples.Slice(f * FrameShift, FrameLength);
            var mean = 0f;
            foreach (var s in frame)
            {
                mean += s;
            }

            mean /= FrameLength;
            Array.Clear(real);
            Array.Clear(imaginary);
            for (var i = FrameLength - 1; i >= 0; i--)
            {
                var previous = i > 0 ? frame[i - 1] - mean : frame[0] - mean;
                real[i] = ((frame[i] - mean) - (Preemphasis * previous)) * _window[i];
            }

            Fft(real, imaginary);
            for (var i = 0; i < power.Length; i++)
            {
                power[i] = (real[i] * real[i]) + (imaginary[i] * imaginary[i]);
            }

            var row = output.AsSpan(f * Bins, Bins);
            for (var b = 0; b < Bins; b++)
            {
                var (first, weights) = _bins[b];
                var energy = 0f;
                for (var i = 0; i < weights.Length; i++)
                {
                    energy += weights[i] * power[first + i];
                }

                row[b] = MathF.Log(MathF.Max(energy, 1.1920929e-7f));
            }
        }

        // Every model here expects the average over the stretch taken away.
        for (var b = 0; b < Bins && frames > 0; b++)
        {
            var sum = 0f;
            for (var f = 0; f < frames; f++)
            {
                sum += output[(f * Bins) + b];
            }

            var average = sum / frames;
            for (var f = 0; f < frames; f++)
            {
                output[(f * Bins) + b] -= average;
            }
        }

        return output;
    }

    /// <summary>In-place radix-2 FFT.</summary>
    private static void Fft(float[] real, float[] imaginary)
    {
        var n = real.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            var bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1)
            {
                j ^= bit;
            }

            j ^= bit;
            if (i < j)
            {
                (real[i], real[j]) = (real[j], real[i]);
                (imaginary[i], imaginary[j]) = (imaginary[j], imaginary[i]);
            }
        }

        for (var length = 2; length <= n; length <<= 1)
        {
            var angle = -2 * Math.PI / length;
            var (stepReal, stepImaginary) = ((float)Math.Cos(angle), (float)Math.Sin(angle));
            for (var start = 0; start < n; start += length)
            {
                var (wReal, wImaginary) = (1f, 0f);
                for (var k = 0; k < length / 2; k++)
                {
                    var (a, b) = (start + k, start + k + (length / 2));
                    var tReal = (real[b] * wReal) - (imaginary[b] * wImaginary);
                    var tImaginary = (real[b] * wImaginary) + (imaginary[b] * wReal);
                    real[b] = real[a] - tReal;
                    imaginary[b] = imaginary[a] - tImaginary;
                    real[a] += tReal;
                    imaginary[a] += tImaginary;
                    (wReal, wImaginary) = ((wReal * stepReal) - (wImaginary * stepImaginary), (wReal * stepImaginary) + (wImaginary * stepReal));
                }
            }
        }
    }
}
