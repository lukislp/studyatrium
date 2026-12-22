// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Client.I18nText;
using StudyLife.Shared.Grading;

namespace StudyLife.Client.Models;

/// <summary>
/// The words of the grading editor, in one place so the editor, the preview line and the tests agree:
/// the name of a scale kind, of a preset, and the message for a rule that was broken. The rules
/// themselves are <see cref="GradingSchemeRules"/>; this only picks a text for their typed error code
/// (the same codes the server answers with, see <c>GradingProblem</c>).
/// </summary>
public static class GradingTexts
{
    public static string? ScaleName(GradingText t, GradeScaleKind kind) => kind switch
    {
        GradeScaleKind.GermanGrade => t.GradingScaleGerman,
        GradeScaleKind.Percentage => t.GradingScalePercentage,
        GradeScaleKind.PassFail => t.GradingScalePassFail,
        _ => t.GradingScalePoints,
    };

    public static string? PassRuleName(GradingText t, PassRule rule) =>
        rule == PassRule.EveryAssessment ? t.GradingPassRuleEvery : t.GradingPassRuleAverage;

    public static string? RoundingName(GradingText t, RoundingMode mode) => mode switch
    {
        RoundingMode.HalfUp => t.GradingRoundingHalfUp,
        RoundingMode.Truncate => t.GradingRoundingTruncate,
        _ => t.GradingRoundingNone,
    };

    /// <summary>A preset's name; a preset without a text of its own (a newly added country) shows its id.</summary>
    public static string PresetName(GradingText t, string id) =>
        id switch
        {
            GradingPresets.GermanyId => t.GradingPresetDe ?? id,
            GradingPresets.SwitzerlandId => t.GradingPresetCh ?? id,
            GradingPresets.UnitedKingdomId => t.GradingPresetUk ?? id,
            _ => id.ToUpperInvariant(),
        };

    /// <summary>The text of a preset band's key. The UK honours bands have texts; a key without one shows as the key itself, and
    /// a text table for further preset keys plugs in here (a user band is free text and never goes through this).</summary>
    public static string BandKeyName(GradingText t, string key) => new ClassificationBand(0m, key).DisplayName(k => k switch
    {
        "first" => t.GradingBandFirst,
        "upper_second" => t.GradingBandUpperSecond,
        "lower_second" => t.GradingBandLowerSecond,
        "third" => t.GradingBandThird,
        _ => null,
    });

    /// <summary>The name of a band as the charts show it: a user band's free text as typed, a preset band's localised
    /// text from the tables (see <see cref="BandKeyName"/>), else its key.</summary>
    public static string BandName(GradingText t, string key, string? label) =>
        new ClassificationBand(0m, key, label).DisplayName(k => BandKeyName(t, k));

    /// <summary>The message for a broken rule. Rules that only a hand-made request can break (an unknown value,
    /// rounding "none" with decimals) share the "not valid" text.</summary>
    public static string? ErrorText(GradingText t, GradingSchemeErrorCode code) => code switch
    {
        GradingSchemeErrorCode.ScaleRangeInvalid => t.GradingErrorScaleRange,
        GradingSchemeErrorCode.ScaleNotCanonical => t.GradingErrorScaleFixed,
        GradingSchemeErrorCode.PassMarkOutsideScale => t.GradingErrorPassMarkOutside,
        GradingSchemeErrorCode.PassMarkEqualsBest => t.GradingErrorPassMarkBest,
        GradingSchemeErrorCode.RoundingDecimalsOutOfRange => t.GradingErrorDecimals,
        GradingSchemeErrorCode.WeightRangeInvalid => t.GradingErrorWeightRange,
        GradingSchemeErrorCode.WeightRangesOverlap => t.GradingErrorWeightOverlap,
        GradingSchemeErrorCode.WeightNegative => t.GradingErrorWeightNegative,
        GradingSchemeErrorCode.WeightsAllZero => t.GradingErrorWeightsAllZero,
        GradingSchemeErrorCode.BandOutsideScale => t.GradingErrorBandOutside,
        GradingSchemeErrorCode.BandsNotStrictlyOrdered => t.GradingErrorBandOrder,
        GradingSchemeErrorCode.BandLabelKeyInvalid or GradingSchemeErrorCode.BandLabelInvalid => t.GradingErrorBandName,
        GradingSchemeErrorCode.BandLabelKeyDuplicate or GradingSchemeErrorCode.BandLabelDuplicate => t.GradingErrorBandDuplicate,
        _ => t.GradingErrorInvalid,
    };

    /// <summary>The messages of the errors whose field is one of <paramref name="fields"/> (exact match), joined for
    /// one field's message line; null when there are none.</summary>
    public static string? MessageFor(GradingText t, IEnumerable<GradingSchemeError>? errors, params string[] fields)
    {
        if (errors == null) return null;
        var messages = errors.Where(e => fields.Contains(e.Field, StringComparer.Ordinal))
            .Select(e => ErrorText(t, e.Code)).Where(m => !string.IsNullOrEmpty(m)).Distinct().ToList();
        return messages.Count == 0 ? null : string.Join(" ", messages);
    }
}
