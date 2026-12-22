// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

namespace StudyLife.Shared.Grading;

/// <summary>Why a course is not part of the programme average (None = it is).</summary>
public enum AverageExclusion
{
    /// <summary>The course counts.</summary>
    None,

    /// <summary>Archived courses never count.</summary>
    Archived,

    /// <summary>The course has no grade yet.</summary>
    NoGrade,

    /// <summary>The grade is derived from incomplete assessments.</summary>
    Provisional,

    /// <summary>The course is graded pass/fail, which has no place in a numeric average.</summary>
    NotNumeric,

    /// <summary>The grade cannot be converted into the programme's scale (no German pivot).</summary>
    NoConversion,

    /// <summary>The scheme has period weights and none covers the course's semester.</summary>
    OutsideSemesterWeights,

    /// <summary>The course's semester range has weight 0.</summary>
    ZeroSemesterWeight,
}

/// <summary>One course's part in the programme average.</summary>
/// <param name="Course">The course's own result (its own scale).</param>
/// <param name="GradeInProgrammeScale">The course grade in the programme scale (converted if needed), null when excluded for lack of a usable grade.</param>
/// <param name="Exclusion">None when the course counts.</param>
public sealed record CourseAverageEntry(
    CourseGradeResult Course,
    decimal? GradeInProgrammeScale,
    AverageExclusion Exclusion);

/// <summary>
/// The programme result: <see cref="Grade"/> in the programme scale (rounded per the scheme),
/// <see cref="GermanGrade"/> as the secondary display, <see cref="Band"/> the classification,
/// and one <see cref="Courses"/> entry per input course (same order) saying why it counts or not.
/// <para>
/// <see cref="IsProvisional"/> is true when every graded course lies in a period of weight 0 (a UK
/// first year): <see cref="Grade"/> is then the plain credit-weighted average of those courses as a
/// preview, it does not count towards the final result, and <see cref="Band"/> is null (a
/// classification is only given for a result that counts). It is false for every normal result.
/// </para>
/// </summary>
public sealed record ProgrammeGradeResult(
    decimal? Grade,
    decimal? GermanGrade,
    ClassificationBand? Band,
    IReadOnlyList<CourseAverageEntry> Courses,
    bool IsProvisional = false);

/// <summary>
/// Executes a grading scheme for a whole programme: which courses count and how they are
/// weighted into one average. Pure, static, decimal.
/// <para>
/// A course counts when it is not archived, has an effective grade (final grade or complete
/// derived grade), is not provisional and is on a numeric scale. A failed grade still counts.
/// Weighting is ECTS times the scheme's semester weight (no period weights = plain ECTS, exactly
/// <c>StudyMetrics.CalcWeightedAverageGrade</c>: when the weights sum to 0 the plain mean of the
/// counted grades; null only for no counted course). When no course counts but some have a grade in a
/// period of weight 0, the result is a flagged preview instead of null (<see cref="ProgrammeGradeResult.IsProvisional"/>).
/// </para>
/// <para>
/// Mixed scales (assumption, kept deliberately simple). A course on another numeric scale (or
/// with another pass mark) than the programme is converted with the German grade as the pivot:
/// <see cref="GradeScale.ToGermanGrade"/> with the course's pass mark, then
/// <see cref="GradeScale.FromGermanGrade"/> into the programme scale with the programme's pass
/// mark. So "the pass mark" and "the best grade" map onto each other and everything in between is
/// linear; it is a recognised approximation, not an official conversion table. A course with the
/// same scale and pass mark is used as is (no conversion, no clamping).
/// </para>
/// </summary>
public static class ProgrammeGradeCalculator
{
    /// <summary>Calculates the programme result.</summary>
    public static ProgrammeGradeResult Calculate(IReadOnlyList<CourseGradeInput> courses, GradingScheme scheme)
    {
        var entries = new List<CourseAverageEntry>(courses.Count);
        var countedGrades = new List<decimal>();
        var weightedSum = 0m;
        var weightTotal = 0m;
        var gradeSum = 0m;
        // Courses that only fail to count because their period weighs 0 (the preview, see ProgrammeGradeResult).
        var zeroWeightSum = 0m;
        var zeroWeightCredits = 0m;
        var zeroWeightGradeSum = 0m;
        var zeroWeightCount = 0;

        foreach (var input in courses)
        {
            var result = CourseGradeCalculator.Calculate(input, scheme);
            var (exclusion, programmeGrade, factor) = Classify(input, result, scheme);
            entries.Add(new CourseAverageEntry(result, programmeGrade, exclusion));
            if (exclusion == AverageExclusion.ZeroSemesterWeight && programmeGrade is { } zeroGrade)
            {
                zeroWeightSum += zeroGrade * input.Ects;
                zeroWeightCredits += input.Ects;
                zeroWeightGradeSum += zeroGrade;
                zeroWeightCount++;
            }
            if (exclusion != AverageExclusion.None || programmeGrade is not { } grade) continue;
            weightedSum += grade * factor;
            weightTotal += factor;
            gradeSum += grade;
            countedGrades.Add(grade);
        }

        if (scheme.Scale.Kind == GradeScaleKind.PassFail)
        {
            return new ProgrammeGradeResult(null, null, null, entries);
        }
        if (countedGrades.Count == 0)
        {
            if (zeroWeightCount == 0) return new ProgrammeGradeResult(null, null, null, entries);
            // Only courses of weight-0 periods have a grade: show their plain credit-weighted average
            // as a preview (same fallback to the unweighted mean as below), flagged, with no band.
            var preview = scheme.Rounding.Apply(
                zeroWeightCredits > 0m ? zeroWeightSum / zeroWeightCredits : zeroWeightGradeSum / zeroWeightCount);
            return new ProgrammeGradeResult(preview, scheme.ToGermanGrade(preview), null, entries, IsProvisional: true);
        }

        var average = weightTotal > 0m ? weightedSum / weightTotal : gradeSum / countedGrades.Count;
        var rounded = scheme.Rounding.Apply(average);
        return new ProgrammeGradeResult(rounded, scheme.ToGermanGrade(rounded), scheme.Classify(rounded), entries);
    }

    private static (AverageExclusion Exclusion, decimal? Grade, decimal Factor) Classify(
        CourseGradeInput input, CourseGradeResult result, GradingScheme scheme)
    {
        if (input.IsArchived) return (AverageExclusion.Archived, null, 0m);
        if (result.Grade is not { } grade) return (AverageExclusion.NoGrade, null, 0m);
        if (result.IsProvisional) return (AverageExclusion.Provisional, null, 0m);

        var converted = ToProgrammeScale(grade, result, scheme);
        if (converted is null)
        {
            var notNumeric = result.Scale.Kind == GradeScaleKind.PassFail || scheme.Scale.Kind == GradeScaleKind.PassFail;
            return (notNumeric ? AverageExclusion.NotNumeric : AverageExclusion.NoConversion, null, 0m);
        }

        var weights = scheme.Aggregation.PeriodWeights;
        var semesterWeight = 1m;
        if (weights is { Count: > 0 })
        {
            var found = false;
            foreach (var range in weights)
            {
                if (input.Semester < range.FirstSemester || input.Semester > range.LastSemester) continue;
                semesterWeight = range.Weight;
                found = true;
                break;
            }
            if (!found) return (AverageExclusion.OutsideSemesterWeights, converted, 0m);
            if (semesterWeight <= 0m) return (AverageExclusion.ZeroSemesterWeight, converted, 0m);
        }
        return (AverageExclusion.None, converted, semesterWeight * input.Ects);
    }

    private static decimal? ToProgrammeScale(decimal grade, CourseGradeResult result, GradingScheme scheme)
    {
        if (result.Scale.Kind == GradeScaleKind.PassFail || scheme.Scale.Kind == GradeScaleKind.PassFail) return null;
        if (result.Scale == scheme.Scale && result.PassMark == scheme.PassMark) return grade;
        var german = result.Scale.ToGermanGrade(grade, result.PassMark);
        return german is { } pivot ? scheme.Scale.FromGermanGrade(pivot, scheme.PassMark) : null;
    }
}
