// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

namespace StudyLife.Shared.Grading;

/// <summary>What is wrong with a grading scheme.</summary>
public enum GradingSchemeErrorCode
{
    /// <summary>A required part (scale, rounding, aggregation, bands) is missing.</summary>
    MissingValue,

    /// <summary>An enum value is not one of the defined members (e.g. unknown id in stored JSON).</summary>
    UnknownValue,

    /// <summary>A points scale needs Min &lt; Max.</summary>
    ScaleRangeInvalid,

    /// <summary>A fixed scale kind (German grade, percentage, pass/fail) deviates from its canonical range/direction.</summary>
    ScaleNotCanonical,

    /// <summary>The pass mark lies outside the scale.</summary>
    PassMarkOutsideScale,

    /// <summary>The pass mark equals the best value, so no German conversion is possible.</summary>
    PassMarkEqualsBest,

    /// <summary>Pass/fail needs the pass mark 1.</summary>
    PassMarkNotPass,

    /// <summary>Rounding decimals outside 0-3.</summary>
    RoundingDecimalsOutOfRange,

    /// <summary>"No rounding" must not carry decimals.</summary>
    RoundingNoneWithDecimals,

    /// <summary>A period weight range is invalid (semesters below 1, or first after last).</summary>
    WeightRangeInvalid,

    /// <summary>Two period weight ranges overlap.</summary>
    WeightRangesOverlap,

    /// <summary>A period weight is negative.</summary>
    WeightNegative,

    /// <summary>Period weights exist but all are 0, so nothing would count.</summary>
    WeightsAllZero,

    /// <summary>A band threshold lies outside the scale.</summary>
    BandOutsideScale,

    /// <summary>Band thresholds are not strictly worsening from the first band to the last.</summary>
    BandsNotStrictlyOrdered,

    /// <summary>A band label key is empty or has characters other than a-z, 0-9, '_' and '.'.</summary>
    BandLabelKeyInvalid,

    /// <summary>Two bands share a label key.</summary>
    BandLabelKeyDuplicate,

    /// <summary>A user band's free-text name is empty, over 40 characters, has control characters or surrounding spaces, or the band also carries a key.</summary>
    BandLabelInvalid,

    /// <summary>Two bands show the same name (compared ignoring case).</summary>
    BandLabelDuplicate,
}

/// <summary>One validation error: what (<see cref="Code"/>) and where (<see cref="Field"/>, e.g. "bands[1].threshold").</summary>
public readonly record struct GradingSchemeError(GradingSchemeErrorCode Code, string Field);

/// <summary>Validation of a <see cref="GradingScheme"/>: pure, no I/O.</summary>
public static class GradingSchemeRules
{
    /// <summary>Largest number of decimals a rounding may keep.</summary>
    public const int MaxRoundingDecimals = 3;

    /// <summary>
    /// All problems of the scheme, in a stable order; empty when the scheme is valid. Also copes
    /// with parts that are null (a scheme read from stored or posted JSON is not guaranteed by the
    /// compiler's nullability).
    /// </summary>
    public static IReadOnlyList<GradingSchemeError> Validate(GradingScheme scheme)
    {
        ArgumentNullException.ThrowIfNull(scheme);
        var errors = new List<GradingSchemeError>();

        ValidateScale(scheme, errors);
        ValidateRounding(scheme.Rounding, errors);
        if (!Enum.IsDefined(scheme.PassRule)) Add(errors, GradingSchemeErrorCode.UnknownValue, "passRule");
        ValidateAggregation(scheme.Aggregation, errors);
        ValidateBands(scheme, errors);
        return errors;
    }

    /// <summary>True when <see cref="Validate"/> finds no error.</summary>
    public static bool IsValid(GradingScheme scheme) => Validate(scheme).Count == 0;

    private static void Add(List<GradingSchemeError> errors, GradingSchemeErrorCode code, string field) =>
        errors.Add(new GradingSchemeError(code, field));

    private static void ValidateScale(GradingScheme scheme, List<GradingSchemeError> errors)
    {
        var scale = scheme.Scale;
        if (scale is null)
        {
            Add(errors, GradingSchemeErrorCode.MissingValue, "scale");
            return;
        }
        if (!Enum.IsDefined(scale.Kind))
        {
            Add(errors, GradingSchemeErrorCode.UnknownValue, "scale.kind");
            return;
        }

        if (scale.Kind == GradeScaleKind.Points)
        {
            if (scale.Min >= scale.Max) Add(errors, GradingSchemeErrorCode.ScaleRangeInvalid, "scale.max");
        }
        else
        {
            var canonical = scale.Kind switch
            {
                GradeScaleKind.GermanGrade => GradeScale.German,
                GradeScaleKind.Percentage => GradeScale.Percentage,
                _ => GradeScale.PassFail,
            };
            if (scale.Min != canonical.Min || scale.Max != canonical.Max || scale.HigherIsBetter != canonical.HigherIsBetter)
                Add(errors, GradingSchemeErrorCode.ScaleNotCanonical, "scale");
        }

        // The pass mark is only meaningful on a sound range.
        if (scale.Min >= scale.Max && scale.Kind == GradeScaleKind.Points) return;

        if (scheme.PassMark < scale.Min || scheme.PassMark > scale.Max)
        {
            Add(errors, GradingSchemeErrorCode.PassMarkOutsideScale, "passMark");
        }
        else if (scale.Kind == GradeScaleKind.PassFail)
        {
            if (scheme.PassMark != 1m) Add(errors, GradingSchemeErrorCode.PassMarkNotPass, "passMark");
        }
        else if (scheme.PassMark == scale.Best)
        {
            Add(errors, GradingSchemeErrorCode.PassMarkEqualsBest, "passMark");
        }
    }

    private static void ValidateRounding(GradeRounding? rounding, List<GradingSchemeError> errors)
    {
        if (rounding is null)
        {
            Add(errors, GradingSchemeErrorCode.MissingValue, "rounding");
            return;
        }
        if (!Enum.IsDefined(rounding.Mode))
        {
            Add(errors, GradingSchemeErrorCode.UnknownValue, "rounding.mode");
            return;
        }
        if (rounding.Mode == RoundingMode.None)
        {
            if (rounding.Decimals != 0) Add(errors, GradingSchemeErrorCode.RoundingNoneWithDecimals, "rounding.decimals");
        }
        else if (rounding.Decimals < 0 || rounding.Decimals > MaxRoundingDecimals)
        {
            Add(errors, GradingSchemeErrorCode.RoundingDecimalsOutOfRange, "rounding.decimals");
        }
    }

    private static void ValidateAggregation(GradeAggregation? aggregation, List<GradingSchemeError> errors)
    {
        if (aggregation is null)
        {
            Add(errors, GradingSchemeErrorCode.MissingValue, "aggregation");
            return;
        }
        if (!Enum.IsDefined(aggregation.Kind)) Add(errors, GradingSchemeErrorCode.UnknownValue, "aggregation.kind");

        var weights = aggregation.PeriodWeights;
        if (weights is null)
        {
            Add(errors, GradingSchemeErrorCode.MissingValue, "aggregation.periodWeights");
            return;
        }
        if (weights.Count == 0) return;

        var anyPositive = false;
        for (var i = 0; i < weights.Count; i++)
        {
            var w = weights[i];
            var field = $"aggregation.periodWeights[{i}]";
            if (w.FirstSemester < 1 || w.LastSemester < w.FirstSemester)
                Add(errors, GradingSchemeErrorCode.WeightRangeInvalid, field);
            if (w.Weight < 0m) Add(errors, GradingSchemeErrorCode.WeightNegative, field + ".weight");
            if (w.Weight > 0m) anyPositive = true;

            for (var j = 0; j < i; j++)
            {
                var other = weights[j];
                if (w.FirstSemester <= other.LastSemester && other.FirstSemester <= w.LastSemester)
                {
                    Add(errors, GradingSchemeErrorCode.WeightRangesOverlap, field);
                    break;
                }
            }
        }
        if (!anyPositive) Add(errors, GradingSchemeErrorCode.WeightsAllZero, "aggregation.periodWeights");
    }

    private static void ValidateBands(GradingScheme scheme, List<GradingSchemeError> errors)
    {
        var bands = scheme.Bands;
        if (bands is null)
        {
            Add(errors, GradingSchemeErrorCode.MissingValue, "bands");
            return;
        }
        var scale = scheme.Scale;
        var canOrder = scale is not null && Enum.IsDefined(scale.Kind);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < bands.Count; i++)
        {
            var band = bands[i];
            var field = $"bands[{i}]";
            if (band.Label is not null)
            {
                if (!IsValidLabel(band.Label) || !string.IsNullOrEmpty(band.LabelKey))
                    Add(errors, GradingSchemeErrorCode.BandLabelInvalid, field + ".label");
                else if (!names.Add("u:" + band.Label))
                    Add(errors, GradingSchemeErrorCode.BandLabelDuplicate, field + ".label");
            }
            else if (!IsValidLabelKey(band.LabelKey))
                Add(errors, GradingSchemeErrorCode.BandLabelKeyInvalid, field + ".labelKey");
            else if (!names.Add("k:" + band.LabelKey))
                Add(errors, GradingSchemeErrorCode.BandLabelKeyDuplicate, field + ".labelKey");

            if (!canOrder) continue;
            if (band.Threshold < scale!.Min || band.Threshold > scale.Max)
                Add(errors, GradingSchemeErrorCode.BandOutsideScale, field + ".threshold");
            else if (i > 0 && !scale.IsBetter(bands[i - 1].Threshold, band.Threshold))
                Add(errors, GradingSchemeErrorCode.BandsNotStrictlyOrdered, field + ".threshold");
        }
    }

    /// <summary>A free-text band name: 1 to 40 characters, already trimmed, no control characters.</summary>
    private static bool IsValidLabel(string label) =>
        label.Length is >= 1 and <= ClassificationBand.MaxLabelLength
        && label == label.Trim()
        && !label.Any(char.IsControl);

    private static bool IsValidLabelKey(string? key)
    {
        if (string.IsNullOrEmpty(key)) return false;
        foreach (var c in key)
        {
            var ok = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '.';
            if (!ok) return false;
        }
        return true;
    }
}
