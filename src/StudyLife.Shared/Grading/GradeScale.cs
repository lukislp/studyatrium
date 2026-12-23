// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Text.Json.Serialization;

namespace StudyLife.Shared.Grading;

/// <summary>
/// The kind of grade scale. The string ids are the persisted/wire form (JSON in the scheme
/// column and API) and never change; renaming a member must not change its id.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<GradeScaleKind>))]
public enum GradeScaleKind
{
    /// <summary>German grade, 1.0 (best) to 5.0, lower is better.</summary>
    [JsonStringEnumMemberName("german_grade")] GermanGrade,

    /// <summary>Percentage, 0 to 100, higher is better.</summary>
    [JsonStringEnumMemberName("percentage")] Percentage,

    /// <summary>Points on a configurable range and direction.</summary>
    [JsonStringEnumMemberName("points")] Points,

    /// <summary>Pass/fail only: 0 = fail, 1 = pass.</summary>
    [JsonStringEnumMemberName("pass_fail")] PassFail,
}

/// <summary>
/// A grade scale as pure data: a kind, the value range and the direction. The fixed kinds
/// (German grade, percentage, pass/fail) have a canonical range - build them with the factories;
/// <see cref="GradingSchemeRules.Validate"/> rejects a scale that deviates from it. Only
/// <see cref="GradeScaleKind.Points"/> is free in range and direction.
/// </summary>
public sealed record GradeScale(GradeScaleKind Kind, decimal Min, decimal Max, bool HigherIsBetter)
{
    /// <summary>1.0 (best) to 5.0, lower is better.</summary>
    public static GradeScale German { get; } = new(GradeScaleKind.GermanGrade, 1.0m, 5.0m, false);

    /// <summary>0 to 100 percent, higher is better.</summary>
    public static GradeScale Percentage { get; } = new(GradeScaleKind.Percentage, 0m, 100m, true);

    /// <summary>0 = fail, 1 = pass.</summary>
    public static GradeScale PassFail { get; } = new(GradeScaleKind.PassFail, 0m, 1m, true);

    /// <summary>A points scale on <paramref name="min"/>..<paramref name="max"/> in either direction.</summary>
    public static GradeScale Points(decimal min, decimal max, bool higherIsBetter) =>
        new(GradeScaleKind.Points, min, max, higherIsBetter);

    /// <summary>The best value of the scale (1.0 for German grades, 100 for percentages).</summary>
    [JsonIgnore]
    public decimal Best => HigherIsBetter ? Max : Min;

    /// <summary>The worst value of the scale (5.0 for German grades, 0 for percentages).</summary>
    [JsonIgnore]
    public decimal Worst => HigherIsBetter ? Min : Max;

    /// <summary>
    /// A typical grade of this scale, for the example in a grade input ("e.g. 1.3"): a good grade,
    /// not the best one. German grade 1.3, percentage 65, pass/fail 1 (passed); on a points scale the
    /// value a fifth of the range below the best, with one decimal (5.0 on the Swiss 1-6 scale). The
    /// decimal keeps the decimals it is meant to be written with ("5.0", "65"), so the caller only
    /// swaps the decimal separator for the UI language.
    /// </summary>
    [JsonIgnore]
    public decimal ExampleValue => Kind switch
    {
        GradeScaleKind.GermanGrade => 1.3m,
        GradeScaleKind.Percentage => 65m,
        GradeScaleKind.PassFail => 1m,
        // Adding 0.0m gives the result one decimal even when the rounding lands on a whole number.
        _ => Math.Clamp(Math.Round(Best - (Best - Worst) / 5m, 1, MidpointRounding.AwayFromZero), Min, Max) + 0.0m,
    };

    /// <summary>
    /// True when <paramref name="value"/> can be entered on this scale: inside the range, and for
    /// pass/fail exactly 0 or 1. A German grade may have any decimals (averages are not rounded).
    /// </summary>
    public bool IsValidValue(decimal value)
    {
        if (value < Min || value > Max) return false;
        return Kind != GradeScaleKind.PassFail || value == 0m || value == 1m;
    }

    /// <summary>True when <paramref name="a"/> is strictly better than <paramref name="b"/>.</summary>
    public bool IsBetter(decimal a, decimal b) => HigherIsBetter ? a > b : a < b;

    /// <summary>
    /// Orders two values by quality: positive when <paramref name="a"/> is better than
    /// <paramref name="b"/>, negative when worse, 0 when equal. Direction-aware, so a sort by
    /// this comparison always puts the best grade first when sorted descending.
    /// </summary>
    public int Compare(decimal a, decimal b) =>
        a == b ? 0 : IsBetter(a, b) ? 1 : -1;

    /// <summary>
    /// The value mapped to 0..1 where 0 is the worst and 1 the best grade of the scale, clamped to
    /// that range. The direction-neutral basis for later conversions. A degenerate scale
    /// (Min == Max) maps to 1.
    /// </summary>
    public decimal Normalize(decimal value)
    {
        var span = Best - Worst;
        if (span == 0m) return 1m;
        return Math.Clamp((value - Worst) / span, 0m, 1m);
    }

    /// <summary>
    /// Converts a value of this scale to a German grade with the modified Bavarian formula
    /// (modifizierte bayerische Formel, the conversion recommended by the German Rectors'
    /// Conference / KMK for foreign grades):
    /// <code>N = 1 + 3 * (Nmax - Nd) / (Nmax - Nmin)</code>
    /// with Nmax = best value of the scale, Nmin = <paramref name="passMark"/> (lowest passing
    /// value) and Nd = the achieved <paramref name="value"/>. The result is clamped to 1.0..5.0.
    /// It is exactly 1.0 for the best value and 4.0 at the pass mark; below the pass mark it
    /// runs on towards 5.0. Works for either direction because the signed differences cancel.
    /// A German-grade scale returns the value itself, clamped. Pass/fail has no conversion
    /// (null), and so does a pass mark equal to the best value (division by zero).
    /// </summary>
    public decimal? ToGermanGrade(decimal value, decimal passMark)
    {
        if (Kind == GradeScaleKind.PassFail) return null;
        if (Kind == GradeScaleKind.GermanGrade) return Math.Clamp(value, 1.0m, 5.0m);
        var denominator = Best - passMark;
        if (denominator == 0m) return null;
        var grade = 1m + 3m * (Best - value) / denominator;
        return Math.Clamp(grade, 1.0m, 5.0m);
    }

    /// <summary>
    /// The inverse of <see cref="ToGermanGrade"/>: a German grade (1.0-5.0) mapped into this scale,
    /// with the same modified Bavarian formula solved for the achieved value:
    /// <code>value = Nmax - (N - 1) * (Nmax - Nmin) / 3</code>
    /// with Nmax = best value of the scale, Nmin = <paramref name="passMark"/> and N the German
    /// grade. 1.0 maps to the best value, 4.0 to the pass mark, 5.0 below it; the result is clamped
    /// into the scale's range. A German-grade scale returns the grade itself, clamped. Pass/fail has
    /// no conversion (null), and so does a pass mark equal to the best value. Round trip:
    /// <c>FromGermanGrade(ToGermanGrade(v, p), p) == v</c> for every v that did not hit the 1.0..5.0
    /// clamp of <see cref="ToGermanGrade"/>; a value clamped to 5.0 comes back as the value for 5.0.
    /// </summary>
    public decimal? FromGermanGrade(decimal germanGrade, decimal passMark)
    {
        if (Kind == GradeScaleKind.PassFail) return null;
        if (Kind == GradeScaleKind.GermanGrade) return Math.Clamp(germanGrade, 1.0m, 5.0m);
        var denominator = Best - passMark;
        if (denominator == 0m) return null;
        var clampedGrade = Math.Clamp(germanGrade, 1.0m, 5.0m);
        var value = Best - (clampedGrade - 1m) * denominator / 3m;
        return Math.Clamp(value, Min, Max);
    }
}
