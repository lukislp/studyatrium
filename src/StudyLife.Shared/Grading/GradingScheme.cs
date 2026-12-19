// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Text.Json.Serialization;

namespace StudyLife.Shared.Grading;

/// <summary>Whether a failed single assessment fails the course/programme on its own.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PassRule>))]
public enum PassRule
{
    /// <summary>Only the (weighted) average must reach the pass mark.</summary>
    [JsonStringEnumMemberName("average_only")] AverageOnly,

    /// <summary>Every single assessment must reach the pass mark.</summary>
    [JsonStringEnumMemberName("every_assessment")] EveryAssessment,
}

/// <summary>How grades are aggregated; the string ids are persisted and never change.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AggregationKind>))]
public enum AggregationKind
{
    /// <summary>Weighted by the course's ECTS credits.</summary>
    [JsonStringEnumMemberName("credit_weighted")] CreditWeighted,
}

/// <summary>
/// An extra weight for the semesters <see cref="FirstSemester"/>..<see cref="LastSemester"/>
/// (inclusive, 1-based; a year is two semesters, so "year 2" is 3..4). The weight is relative:
/// only the ratios between the weights matter, they do not have to sum to 1. 0 is allowed so a
/// scheme can say "this year does not count" (a first year in a UK degree).
/// </summary>
public sealed record SemesterWeight(int FirstSemester, int LastSemester, decimal Weight);

/// <summary>
/// How the programme average is built. <see cref="Kind"/> is credit weighting; the optional
/// <see cref="PeriodWeights"/> multiply each course's credits by its period's weight.
/// <para>
/// Semantics the later calculation PRs must keep: with no period weights this is exactly
/// today's <c>StudyMetrics.CalcWeightedAverageGrade</c> - sum(grade * ects) / sum(ects), and
/// when the ECTS sum is 0 the plain unweighted mean (not null; null only for no grades). With
/// period weights the factor is weight * ects, and a course whose semester lies in no range is
/// not counted. The zero-credit fallback applies to the weighted sum in the same way.
/// </para>
/// </summary>
public sealed record GradeAggregation(AggregationKind Kind, IReadOnlyList<SemesterWeight> PeriodWeights)
{
    /// <summary>Plain credit weighting without period weights - today's behaviour.</summary>
    public static GradeAggregation CreditWeighted { get; } =
        new(AggregationKind.CreditWeighted, Array.AsReadOnly(Array.Empty<SemesterWeight>()));

    /// <summary>Credit weighting with period weights.</summary>
    public static GradeAggregation CreditWeightedBy(params SemesterWeight[] weights) =>
        new(AggregationKind.CreditWeighted, Array.AsReadOnly((SemesterWeight[])weights.Clone()));
}

/// <summary>
/// A classification band (for example "First", "2:1", "Distinction"): reached when a grade is
/// at least as good as <see cref="Threshold"/> in the scale's direction. <see cref="LabelKey"/>
/// is a stable key for later translation, never display text (lower-case letters, digits, '_' and '.').
/// A band is either a <b>preset band</b> (<see cref="Label"/> null, the key is localised through the
/// text tables) or a <b>user band</b> (<see cref="Label"/> set: free text shown exactly as typed,
/// <see cref="LabelKey"/> then empty). Stored JSON: <c>{"threshold":70,"labelKey":"first"}</c> reads as
/// before; a user band is <c>{"threshold":70,"labelKey":"","label":"2:1"}</c>.
/// </summary>
public sealed record ClassificationBand(decimal Threshold, string LabelKey, string? Label = null)
{
    /// <summary>Longest free-text band name.</summary>
    public const int MaxLabelLength = 40;

    /// <summary>A user band with a free-text name.</summary>
    public static ClassificationBand User(decimal threshold, string label) => new(threshold, "", label);

    /// <summary>True for a band with a free-text name, false for a preset band with a text key.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsUserBand => Label is not null;

    /// <summary>What to show: the free text of a user band as typed, otherwise the text of the key as
    /// <paramref name="textForKey"/> gives it (null = no translation, the key itself).</summary>
    public string DisplayName(Func<string, string?>? textForKey = null) =>
        Label ?? textForKey?.Invoke(LabelKey) ?? LabelKey;
}

/// <summary>
/// A grading scheme: pure, immutable, user-editable data describing how grades of one study
/// programme work. Presets (<see cref="GradingPresets"/>) are only starting values. The scheme
/// carries no behaviour that depends on a country: a new country is a new preset, a new rule
/// kind is a new enum value plus its handling. Check with <see cref="GradingSchemeRules.Validate"/>.
/// </summary>
/// <param name="Scale">The grade scale.</param>
/// <param name="PassMark">The worst passing value (inside the scale; a German 4.0, a UK 40).</param>
/// <param name="Rounding">Rounding of computed averages.</param>
/// <param name="PassRule">Whether single assessments must pass on their own.</param>
/// <param name="Aggregation">How the programme average is weighted.</param>
/// <param name="Bands">Classification bands, best first; may be empty.</param>
public sealed record GradingScheme(
    GradeScale Scale,
    decimal PassMark,
    GradeRounding Rounding,
    PassRule PassRule,
    GradeAggregation Aggregation,
    IReadOnlyList<ClassificationBand> Bands)
{
    /// <summary>True when <paramref name="value"/> reaches the pass mark in the scale's direction.</summary>
    public bool IsPassing(decimal value) => Scale.Compare(value, PassMark) >= 0;

    /// <summary>
    /// The first (best) band <paramref name="value"/> reaches, or null when there are no bands or
    /// the value is below all of them.
    /// </summary>
    public ClassificationBand? Classify(decimal value)
    {
        foreach (var band in Bands)
        {
            if (Scale.Compare(value, band.Threshold) >= 0) return band;
        }
        return null;
    }

    /// <summary>The value converted to a German grade (see <see cref="GradeScale.ToGermanGrade"/>).</summary>
    public decimal? ToGermanGrade(decimal value) => Scale.ToGermanGrade(value, PassMark);
}
