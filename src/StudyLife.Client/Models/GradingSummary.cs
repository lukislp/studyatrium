// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Client.I18nText;
using StudyLife.Client.Services;
using StudyLife.Shared.Grading;

namespace StudyLife.Client.Models;

/// <summary>
/// The one-line preview of a grading scheme ("German grade (1 to 5) · Pass from 4.0 · no rounding ·
/// weighted by ECTS"), built from the scheme and the texts only. Numbers follow the UI language
/// (<see cref="LocalNumber"/>). The pieces are separate texts, not one sentence, so every language
/// can word them without a grammar that depends on the others.
/// </summary>
public static class GradingSummary
{
    private const string Separator = " · ";

    public static string Describe(GradingScheme scheme, GradingText t)
    {
        var parts = new List<string>();
        parts.Add(ScalePart(t, scheme.Scale));
        if (scheme.Scale.Kind != GradeScaleKind.PassFail)
            parts.Add(string.Format(t.GradingPreviewPassFrom ?? "{0}", Number(scheme.Scale, scheme.PassMark)));

        parts.Add(scheme.Rounding.Mode switch
        {
            RoundingMode.HalfUp => string.Format(t.GradingPreviewRoundHalfUp ?? "{0}", scheme.Rounding.Decimals),
            RoundingMode.Truncate => string.Format(t.GradingPreviewRoundTruncate ?? "{0}", scheme.Rounding.Decimals),
            _ => t.GradingPreviewRoundNone ?? "",
        });
        if (scheme.PassRule == PassRule.EveryAssessment) parts.Add(t.GradingPreviewEveryAssessment ?? "");
        parts.Add((scheme.Aggregation.PeriodWeights.Count == 0 ? t.GradingPreviewWeightEcts : t.GradingPreviewWeightEctsSemester) ?? "");
        if (scheme.Bands.Count > 0) parts.Add(string.Format(t.GradingPreviewBands ?? "{0}", scheme.Bands.Count));
        return Join(parts);
    }

    /// <summary>A course's own grading in a line; "like the programme" when it has none.</summary>
    public static string DescribeCourse(CourseGradingForm form, GradingText t)
    {
        if (!form.IsOverridden) return t.GradingCourseLikeProgramme ?? "";
        var parts = new List<string>();
        if (form.Scale is { } scale)
        {
            parts.Add(ScalePart(t, scale.ToScale()));
            if (scale.ShowPassMark)
                parts.Add(string.Format(t.GradingPreviewPassFrom ?? "{0}", Number(scale.ToScale(), scale.PassMark)));
        }
        if (form.PassRule is { } rule) parts.Add(GradingTexts.PassRuleName(t, rule) ?? "");
        return Join(parts);
    }

    private static string ScalePart(GradingText t, GradeScale scale) =>
        scale.Kind == GradeScaleKind.Points
            ? string.Format(t.GradingPreviewPoints ?? "{0}", Number(scale, scale.Min), Number(scale, scale.Max))
            : GradingTexts.ScaleName(t, scale.Kind) ?? "";

    // German grades are written with one decimal (4,0); the other scales drop a trailing ".0".
    private static string Number(GradeScale scale, decimal value) =>
        LocalNumber.Number(value, scale.Kind == GradeScaleKind.GermanGrade ? "0.0#" : "0.##");

    private static string Join(IEnumerable<string> parts) =>
        string.Join(Separator, parts.Where(p => !string.IsNullOrEmpty(p)));
}
