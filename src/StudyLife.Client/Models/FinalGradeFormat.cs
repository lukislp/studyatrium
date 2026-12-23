// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Client.Services;
using StudyLife.Shared.Grading;

namespace StudyLife.Client.Models;

/// <summary>
/// The texts around the final grade of a course (the "Course completed" dialog): the example in
/// the input and the range message, both following the course's grading scale instead of assuming
/// a German grade. Which values are valid is <see cref="GradeScale.IsValidValue"/>; this only writes
/// it in the UI language. Pure functions, the texts are passed in.
/// </summary>
public static class FinalGradeFormat
{
    /// <summary>
    /// The input example, e.g. "e.g. 1,3" for a German grade, "e.g. 65" for a percentage, "e.g. 5,0"
    /// on the Swiss 1-6 scale. <paramref name="format"/> holds "{0}" for the number.
    /// </summary>
    public static string Example(string format, GradeScale scale) =>
        string.Format(format, LocalNumber.Number(scale.ExampleValue, "G"));

    /// <summary>The range message ("Enter a grade between 0 and 100."); <paramref name="format"/> holds "{0}" and "{1}".</summary>
    public static string Range(string format, GradeScale scale) =>
        string.Format(format, AssessmentFormat.Score(scale.Min, scale), AssessmentFormat.Score(scale.Max, scale));

    /// <summary>The range message when <paramref name="grade"/> is no value of <paramref name="scale"/>, otherwise null (no grade is valid).</summary>
    public static string? Validate(decimal? grade, GradeScale scale, string format) =>
        grade is { } value && !scale.IsValidValue(value) ? Range(format, scale) : null;
}
