// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Globalization;
using StudyLife.Shared.Grading;

namespace StudyLife.Shared;

/// <summary>
/// Where a grade sits on a chart axis and how the grade distribution is bucketed, for any grading
/// scale. Pure functions on the programme's scheme; the client only draws what comes out. With the
/// German scale every number is the one the charts always had (the German scale is the special case
/// of the same formulas: 5.0 at the bottom, 1.0 at the top).
/// </summary>
public static class GradeChartMath
{
    /// <summary>
    /// The position of a grade on the axis: 0 at the worst end of the scale, 1 at the best end,
    /// whatever the direction of the scale (higher-is-better scales run upwards, the German scale
    /// downwards). Not clamped, so a caller decides how to treat a value outside the scale. A
    /// degenerate scale maps to 1.
    /// </summary>
    public static double Position(GradeScale scale, decimal grade)
    {
        var worst = (double)scale.Worst;
        var span = worst - (double)scale.Best;
        return span == 0 ? 1.0 : (worst - (double)grade) / span;
    }

    /// <summary>The height of a bar for a grade in percent (better grades give taller bars), clamped to 0..100.</summary>
    public static double BarPercent(GradeScale scale, decimal grade) =>
        Math.Clamp(Position(scale, grade) * 100, 0, 100);

    /// <summary>
    /// The position of a scatter dot in percent with a 5% margin on both ends, so edge points are
    /// not clipped at the card border; the best grade sits on top.
    /// </summary>
    public static double MarginPercent(GradeScale scale, decimal grade) =>
        5 + Math.Clamp(Position(scale, grade), 0, 1) * 90;

    private static readonly (string Label, decimal UpTo)[] GermanBuckets =
    [
        ("1,0–1,5", 1.5m), ("1,6–2,0", 2.0m), ("2,1–2,5", 2.5m),
        ("2,6–3,0", 3.0m), ("3,1–3,5", 3.5m), ("3,6–4,0", 4.0m), ("> 4,0", decimal.MaxValue),
    ];

    /// <summary>
    /// The grade distribution of <paramref name="grades"/> (grades in the scheme's scale), best
    /// bucket first, with <see cref="StatsGradeBucketDto.Percent"/> relative to the fullest bucket.
    /// <list type="bullet">
    /// <item>With classification bands: one bucket per band (named by the band) and a last one for
    /// everything below the lowest band.</item>
    /// <item>Without bands, German scale: the half-grade buckets 1,0-1,5 ... "&gt; 4,0" it always had.</item>
    /// <item>Without bands, any other numeric scale: equal-width ranges (at most 10) of a round
    /// width, a range holds its lower and not its upper bound, the best range also holds the best
    /// value.</item>
    /// <item>Pass/fail has no distribution: an empty list.</item>
    /// </list>
    /// Labels write the decimal comma like every server-built grade label (the client localizes it).
    /// </summary>
    public static List<StatsGradeBucketDto> Distribution(GradingScheme scheme, IEnumerable<decimal> grades)
    {
        var scale = scheme.Scale;
        if (scale.Kind == GradeScaleKind.PassFail) return [];
        var values = grades.ToList();

        List<StatsGradeBucketDto> buckets;
        if (scheme.Bands.Count > 0) buckets = ByBands(scheme, values);
        else if (scale.Kind == GradeScaleKind.GermanGrade) buckets = ByGermanHalfGrades(values);
        else buckets = ByEqualWidth(scale, values);

        var max = Math.Max(1, buckets.Max(b => b.Count));
        foreach (var b in buckets) b.Percent = b.Count / (double)max * 100;
        return buckets;
    }

    private static List<StatsGradeBucketDto> ByGermanHalfGrades(List<decimal> grades)
    {
        var counts = new int[GermanBuckets.Length];
        foreach (var grade in grades)
        {
            for (var i = 0; i < GermanBuckets.Length; i++)
            {
                if (grade <= GermanBuckets[i].UpTo) { counts[i]++; break; }
            }
        }
        return GermanBuckets.Select((b, i) => new StatsGradeBucketDto { Label = b.Label, Count = counts[i] }).ToList();
    }

    private static List<StatsGradeBucketDto> ByBands(GradingScheme scheme, List<decimal> grades)
    {
        var bands = scheme.Bands;
        var counts = new int[bands.Count + 1];
        foreach (var grade in grades)
        {
            var band = scheme.Classify(grade);
            var index = band is null ? bands.Count : IndexOf(bands, band);
            counts[index]++;
        }
        var higher = scheme.Scale.HigherIsBetter;
        var result = new List<StatsGradeBucketDto>();
        for (var i = 0; i < bands.Count; i++)
        {
            result.Add(new StatsGradeBucketDto
            {
                Label = (higher ? "≥ " : "≤ ") + Number(bands[i].Threshold),
                Count = counts[i],
                BandLabelKey = bands[i].LabelKey,
                BandLabel = bands[i].Label,
            });
        }
        result.Add(new StatsGradeBucketDto
        {
            Label = (higher ? "< " : "> ") + Number(bands[^1].Threshold),
            Count = counts[bands.Count],
        });
        return result;
    }

    private static int IndexOf(IReadOnlyList<ClassificationBand> bands, ClassificationBand band)
    {
        for (var i = 0; i < bands.Count; i++)
        {
            if (ReferenceEquals(bands[i], band)) return i;
        }
        return bands.Count;
    }

    private static List<StatsGradeBucketDto> ByEqualWidth(GradeScale scale, List<decimal> grades)
    {
        var span = scale.Max - scale.Min;
        var width = RoundWidth(span);
        var count = (int)Math.Ceiling(span / width);
        var counts = new int[count];
        foreach (var grade in grades)
        {
            var index = (int)Math.Clamp(Math.Floor((grade - scale.Min) / width), 0, count - 1);
            counts[index]++;
        }
        var result = new List<StatsGradeBucketDto>();
        for (var step = 0; step < count; step++)
        {
            // Best range first: the top range of a higher-is-better scale, the bottom one otherwise.
            var index = scale.HigherIsBetter ? count - 1 - step : step;
            var low = scale.Min + index * width;
            var high = Math.Min(scale.Max, low + width);
            result.Add(new StatsGradeBucketDto { Label = $"{Number(low)}–{Number(high)}", Count = counts[index] });
        }
        return result;
    }

    /// <summary>The smallest of 1, 2, 5 times a power of ten that cuts the span into at most 10 ranges.</summary>
    private static decimal RoundWidth(decimal span)
    {
        for (var power = 0.1m; power <= 1_000_000m; power *= 10m)
        {
            foreach (var factor in new[] { 1m, 2m, 5m })
            {
                var width = power * factor;
                if (Math.Ceiling(span / width) <= 10) return width;
            }
        }
        return span;
    }

    private static string Number(decimal value) =>
        value.ToString("0.##", CultureInfo.InvariantCulture).Replace('.', ',');
}
