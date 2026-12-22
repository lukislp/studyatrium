// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Diagnostics.CodeAnalysis;

namespace StudyLife.Shared.Grading;

/// <summary>A named starting value for a grading scheme, found by its stable <see cref="Id"/>.</summary>
public sealed record GradingPreset(string Id, GradingScheme Scheme);

/// <summary>
/// The presets a user can start from. A preset is plain data: adding a country is one more entry
/// in <see cref="All"/>, no new code. Presets are not special at run time:
/// a programme stores its own copy of the scheme and the user may change it.
/// </summary>
public static class GradingPresets
{
    /// <summary>Stable id of the Germany preset.</summary>
    public const string GermanyId = "de";

    /// <summary>
    /// Germany: German grade 1.0-5.0 (lower is better), pass mark 4.0, no rounding of the average
    /// (what the app does today; <c>StudyMetrics.FormatGrade</c> rounds only for display), only the
    /// average has to pass, plain credit weighting, no classification bands.
    /// </summary>
    public static GradingScheme Germany { get; } = new(
        GradeScale.German,
        4.0m,
        GradeRounding.None,
        PassRule.AverageOnly,
        GradeAggregation.CreditWeighted,
        Array.AsReadOnly(Array.Empty<ClassificationBand>()));

    /// <summary>Stable id of the Switzerland preset.</summary>
    public const string SwitzerlandId = "ch";

    /// <summary>
    /// Switzerland: points 1-6 (higher is better, 6 best, 1 worst), pass mark 4, the average rounded
    /// half up to two decimals (Swiss averages are kept to two decimals; lecturers enter course grades
    /// in quarter or half steps, so no step rounding is needed), only the average has to pass, plain
    /// credit weighting, no classification bands. Covers the 1-6 scales of ETH and EPFL.
    /// </summary>
    public static GradingScheme Switzerland { get; } = new(
        GradeScale.Points(1m, 6m, true),
        4m,
        GradeRounding.HalfUp(2),
        PassRule.AverageOnly,
        GradeAggregation.CreditWeighted,
        Array.AsReadOnly(Array.Empty<ClassificationBand>()));

    /// <summary>Stable id of the United Kingdom preset.</summary>
    public const string UnitedKingdomId = "uk";

    /// <summary>
    /// United Kingdom: percentage 0-100 (higher is better), pass mark 40, marks rounded half up to a
    /// whole percent, only the average has to pass (a module mark of 40 passes the module; a module
    /// that requires every component to pass can switch the pass rule for that course), credit
    /// weighting with per-year weights: year 1 (semesters 1-2) weighs 0 (it must be passed but does
    /// not count towards the classification), every later year (semesters 3-12) weighs the same.
    /// Universities differ here (many weigh year 2 and the final year 1:2 or 1:3, integrated masters
    /// often 1:3:5), so the weights are a starting value the user adjusts. Classification bands (the
    /// usual honours boundaries): First 70, Upper second (2:1) 60, Lower second (2:2) 50, Third 40.
    /// </summary>
    public static GradingScheme UnitedKingdom { get; } = new(
        GradeScale.Percentage,
        40m,
        GradeRounding.HalfUp(0),
        PassRule.AverageOnly,
        GradeAggregation.CreditWeightedBy(new SemesterWeight(1, 2, 0m), new SemesterWeight(3, 12, 1m)),
        Array.AsReadOnly(new[]
        {
            new ClassificationBand(70m, "first"),
            new ClassificationBand(60m, "upper_second"),
            new ClassificationBand(50m, "lower_second"),
            new ClassificationBand(40m, "third"),
        }));

    /// <summary>All presets in display order.</summary>
    public static IReadOnlyList<GradingPreset> All { get; } = Array.AsReadOnly(new[]
    {
        new GradingPreset(GermanyId, Germany),
        new GradingPreset(SwitzerlandId, Switzerland),
        new GradingPreset(UnitedKingdomId, UnitedKingdom),
    });

    /// <summary>Looks a preset up by its id (ordinal, case-sensitive); false for an unknown id.</summary>
    public static bool TryGet(string? id, [NotNullWhen(true)] out GradingScheme? scheme)
    {
        foreach (var preset in All)
        {
            if (string.Equals(preset.Id, id, StringComparison.Ordinal))
            {
                scheme = preset.Scheme;
                return true;
            }
        }
        scheme = null;
        return false;
    }
}
