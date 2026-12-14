using System;
using PhysSE.Core;

internal static class FlowingWaterBubbleChecks
{
    private const int Rate = 48_000;
    private const int Size = Rate * 5;

    internal static void Run()
    {
        var creek = new FlowingWaterParams
        {
            FlowSpeedMs = 1.04f,
            WaterDepthM = 0.071f,
            SlopeDeg = 5.8f,
            BedRoughnessM = 0.044f,
            Aeration = 0.58f
        };
        var creekWithoutBubbles = creek.Clone();
        creekWithoutBubbles.Aeration = 0f;

        // The only source that differs between these matched dry renders is bubbles.
        var wet = Render(creek);
        var bed = Render(creekWithoutBubbles);
        if (!wet.AsSpan().SequenceEqual(Render(creek)))
            throw new InvalidOperationException("Water texture is not deterministic.");
        var bubble = new float[Size];
        double bedPower = 0.0, bubblePower = 0.0;
        for (int i = 0; i < Size; i++)
        {
            bubble[i] = wet[i] - bed[i];
            if (!float.IsFinite(bubble[i]))
                throw new InvalidOperationException("Bubble layer is not finite.");
            bubblePower += bubble[i] * bubble[i];
            bedPower += bed[i] * bed[i];
        }
        if (bubblePower < 0.35 * bedPower)
            throw new InvalidOperationException("The foreground bubble layer was lost.");

        double stationary = StationaryPeakFraction(bubble);
        if (stationary > 0.48)
            throw new InvalidOperationException($"Bubble layer rings too steadily ({stationary:P1}).");
    }

    private static float[] Render(FlowingWaterParams p)
    {
        var samples = new float[Size];
        FlowingWaterSynthesizer.Synthesize(samples, Rate, p, 362219);
        return samples;
    }

    private static double StationaryPeakFraction(float[] x)
    {
        // In successive 16 ms windows, find a narrow local tone if the loudest
        // bin holds >17.8% of its band's energy. A fixed synth tone often stays
        // within one 62.5 Hz bin of the previous frame. This is a regression
        // proxy for this input, not a universal measure of naturalness.
        const int length = 768, hop = 192, low = 6, high = 72;
        var window = new double[length];
        var frame = new double[length];
        var coeff = new double[high + 1];
        for (int i = 0; i < length; i++)
            window[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / length);
        for (int k = low; k <= high; k++)
            coeff[k] = 2 * Math.Cos(2 * Math.PI * k / length);
        int last = -2, frames = 0, stationary = 0;
        for (int start = 0; start <= x.Length - length; start += hop)
        {
            for (int i = 0; i < length; i++) frame[i] = x[start + i] * window[i];
            double peak = 0, total = 0;
            int strongest = 0;
            for (int k = low; k <= high; k++)
            {
                double s0 = 0, s1 = 0;
                for (int i = 0; i < length; i++)
                {
                    double next = coeff[k] * s0 - s1 + frame[i];
                    s1 = s0;
                    s0 = next;
                }
                double power = s0 * s0 + s1 * s1 - coeff[k] * s0 * s1;
                total += power;
                if (power > peak)
                {
                    peak = power;
                    strongest = k;
                }
            }
            if (frames > 0 && total > 0 && peak / total > 0.177827941 && Math.Abs(strongest - last) <= 1)
                stationary++;
            last = strongest;
            frames++;
        }
        return (double)stationary / Math.Max(1, frames - 1);
    }
}
