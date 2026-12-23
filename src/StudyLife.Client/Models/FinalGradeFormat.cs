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

    /// <summary>
    /// What to tell about the grade field on save: the range message when the typed text could not
    /// be read as a number (<paramref name="unreadable"/>; it is no value of the scale either) or
    /// the grade is outside the scale, otherwise null. An empty field is no grade, not unreadable.
    /// </summary>
    public static string? Check(decimal? grade, bool unreadable, GradeScale scale, string format) =>
        unreadable ? Range(format, scale) : Validate(grade, scale, format);

    /// <summary>
    /// A stored grade as it appears in the input, in the UI language and written like the scale
    /// writes its values: a German grade keeps one decimal ("1.0", "1.3"), a percentage or other
    /// scale drops a trailing ".0" ("65", "5.5"). "" when no grade is set.
    /// </summary>
    public static string Input(decimal? grade, GradeScale scale) => AssessmentFormat.ScoreInput(grade, scale);
}
