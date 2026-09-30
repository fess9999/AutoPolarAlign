using AutoPolarAlign.NinaPlugin.Settings;

namespace AutoPolarAlign.NinaPlugin.Alignment;

/// <summary>
/// How many steps a <c>MOVE AZ</c> needs for a given movement: <c>steps = TakeUp + StepsPerArcmin × arcmin</c>.
/// </summary>
/// <remarks>
/// <para><b>Why affine, not a ratio (2026-09-28).</b> The firmware counts steps only from rod
/// contact, yet every move still loses ~500–700 steps before the mount moves — the loss sits
/// downstream of the contact sensor, so counting from touch cannot remove it. Fitting all 326 AZ
/// corrections logged since 2026-07-08 gave take-up ≈ 600 st and slope ≈ 600 st/', whether the
/// movement was measured in-cycle or fresh-to-fresh. A single ratio cannot represent that: small
/// moves read 1500–2000 st/', large ones ~600. alg2 learns mostly from small in-cycle moves, so
/// its ratio median climbed to 1400–1770, and the first large move of every night then
/// over-corrected ~2.7× and changed sign (09-25, 09-27, 09-28).</para>
/// <para><b>How it is learned.</b> Weighted Theil–Sen over (steps, moved) pairs: the slope is the
/// median of the pairwise slopes, each weighted by how far apart the two moves were; the take-up
/// is the median of <c>steps − slope × moved</c>. It is robust to outliers the way the old
/// median was, and needs no setting. Weighting matters: replayed over the history with a
/// 30-sample buffer, the unweighted form swung to 136 and 2254 st/' whenever the buffer held only
/// small moves, while the weighted form stayed within 585–760.</para>
/// <para>Reversal moves are not samples: the extra loss on a reversal ranged −500…15,000 steps
/// and depends on how the screws were loaded before — it is not a constant (see AlignmentLoop).</para>
/// </remarks>
public sealed record AzMotionModel(double TakeUpSteps, double StepsPerArcmin, string Source)
{
    /// <summary>Samples kept in the buffer — 30 held the slope within 585–760 on replay; 20 did not.</summary>
    public const int MaxSamples = 30;

    /// <summary>Fewest samples, and fewest usable slopes, before the affine fit is trusted.</summary>
    public const int MinSamples = 5;

    /// <summary>Two moves closer than this in movement say nothing about the slope — the
    /// in-cycle read carries ~0.05' of noise, and their difference would be mostly that.</summary>
    public const double MinSeparationArcmin = 0.3;

    /// <summary>Steps to move the mount by <paramref name="arcmin"/>.</summary>
    public long StepsFor(double arcmin) => (long)Math.Round(TakeUpSteps + StepsPerArcmin * arcmin);

    /// <summary>Movement <paramref name="steps"/> should produce: nothing until the take-up is spent.</summary>
    public double ExpectedMove(long steps) => Math.Max(0, steps - TakeUpSteps) / StepsPerArcmin;

    public string Describe() => TakeUpSteps > 0
        ? $"take-up {TakeUpSteps:F0}st + {StepsPerArcmin:F1} st/' ({Source})"
        : $"{StepsPerArcmin:F1} st/' ({Source})";

    /// <summary>Short form for the panel: <c>681 + 596.7 st/'</c>.</summary>
    public string Compact() => TakeUpSteps > 0
        ? $"{TakeUpSteps:F0} + {StepsPerArcmin:F1} st/'"
        : $"{StepsPerArcmin:F1} st/'";

    /// <summary>
    /// The best model the samples support: the affine fit, else a plain ratio (the median of
    /// steps / moved over moves of at least <paramref name="floorArcmin"/>), else null.
    /// </summary>
    public static AzMotionModel? Fit(IReadOnlyList<AzMoveSample> samples, double floorArcmin)
    {
        if (FitAffine(samples) is { } affine) return affine;

        var ratios = samples.Where(s => s.Moved >= floorArcmin).Select(s => s.Steps / s.Moved).ToList();
        return ratios.Count == 0
            ? null
            : new AzMotionModel(0, AlignmentLoop.Median(ratios), $"ratio, n={ratios.Count} — too few for take-up");
    }

    /// <summary>Weighted Theil–Sen fit, or null when the samples cannot pin a slope down.</summary>
    public static AzMotionModel? FitAffine(IReadOnlyList<AzMoveSample> samples)
    {
        if (samples.Count < MinSamples) return null;

        var slopes  = new List<double>();
        var weights = new List<double>();
        for (int i = 0; i < samples.Count; i++)
        for (int j = i + 1; j < samples.Count; j++)
        {
            double dx = samples[i].Moved - samples[j].Moved;
            if (Math.Abs(dx) < MinSeparationArcmin) continue;
            slopes.Add((samples[i].Steps - samples[j].Steps) / dx);
            weights.Add(Math.Abs(dx));
        }
        if (slopes.Count < MinSamples) return null;

        double k = WeightedMedian(slopes, weights);
        if (!(k > 0)) return null;   // noise, or a buffer of stalled moves — no usable slope

        double d = AlignmentLoop.Median(samples.Select(s => s.Steps - k * s.Moved).ToList());
        return new AzMotionModel(Math.Max(0, d), k, $"n={samples.Count}");
    }

    public static double WeightedMedian(IReadOnlyList<double> values, IReadOnlyList<double> weights)
    {
        var order = Enumerable.Range(0, values.Count).OrderBy(i => values[i]).ToArray();
        double half = weights.Sum() / 2, cum = 0;
        foreach (int i in order)
        {
            cum += weights[i];
            if (cum >= half) return values[i];
        }
        return values[order[^1]];
    }
}
