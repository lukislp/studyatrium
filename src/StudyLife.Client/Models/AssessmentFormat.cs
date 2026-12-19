// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Client.Services;
using StudyLife.Shared.Grading;

namespace StudyLife.Client.Models;

/// <summary>
/// How the numbers of the assessment editor are written and read: in the UI language (decimal comma
/// or point, <see cref="LocalNumber"/>) and by the scale they are in. Typed numbers accept both
/// separators in every language. Pure functions, no texts.
/// </summary>
public static class AssessmentFormat
{
    /// <summary>A score or target as shown to read: German grades keep one decimal ("2,0"), other scales drop a trailing ".0".</summary>
    public static string Score(decimal value, GradeScale scale) =>
        LocalNumber.Number(value, scale.Kind == GradeScaleKind.GermanGrade ? "0.0###" : "0.####");

    /// <summary>A stored score as it appears in an input field ("" = none).</summary>
    public static string ScoreInput(decimal? value, GradeScale scale) => value is { } v ? Score(v, scale) : "";

    /// <summary>A weight as shown and typed ("60", "0,5").</summary>
    public static string Weight(decimal weight) => LocalNumber.Number(weight, "0.####");

    /// <summary>Reads a typed number; "," and "." both count as the decimal separator.</summary>
    public static bool TryParse(string? text, out decimal value) => LocalNumber.TryParseGrade(text, out value);

    /// <summary>
    /// A course grade the way the scheme keeps it: with the decimals of its rounding, otherwise two
    /// decimals for a German grade and up to two for the other scales (an average is rarely round).
    /// </summary>
    public static string Grade(decimal grade, GradingScheme scheme)
    {
        if (scheme.Rounding.Mode != RoundingMode.None)
        {
            var decimals = Math.Clamp(scheme.Rounding.Decimals, 0, 3);
            return LocalNumber.Number(grade, decimals == 0 ? "0" : "0." + new string('0', decimals));
        }
        return LocalNumber.Number(grade, scheme.Scale.Kind == GradeScaleKind.GermanGrade ? "0.00" : "0.##");
    }

    /// <summary>
    /// The average a user has to reach on the outstanding assessments, shown with two decimals and
    /// rounded to the side that suffices (up on a higher-is-better scale, down on a lower-is-better
    /// one), so the shown number is never a hair too easy. Kept inside the scale.
    /// </summary>
    public static string Required(decimal required, GradeScale scale)
    {
        var scaled = required * 100m;
        var safe = (scale.HigherIsBetter ? Math.Ceiling(scaled) : Math.Floor(scaled)) / 100m;
        return LocalNumber.Number(Math.Clamp(safe, scale.Min, scale.Max), "0.##");
    }

    /// <summary>The share of the weight that is graded as whole percent, rounded down so "100" only shows when everything is.</summary>
    public static string Percent(decimal share) =>
        LocalNumber.Number(Math.Floor(Math.Clamp(share, 0m, 1m) * 100m), "0");
}
