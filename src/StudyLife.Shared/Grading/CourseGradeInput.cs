// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

namespace StudyLife.Shared.Grading;

/// <summary>
/// One graded or still open assessment (an exam, a quiz, a lab report). <see cref="Weight"/> is
/// relative (it does not have to sum to 100 with its siblings); a negative weight counts as 0.
/// <see cref="Grade"/> is a value of the course's scale, or null while the assessment is still open.
/// </summary>
public sealed record AssessmentInput(decimal Weight, decimal? Grade);

/// <summary>
/// A group of assessments (for example "Quizzes", weight 20, ten quizzes). Groups are one level
/// deep on purpose: a group holds assessments, never other groups. The group's
/// <see cref="Weight"/> is relative to the course's other top-level assessments and groups; the
/// items inside are weighted by their own weights, or equally when all of them are 0.
/// </summary>
public sealed record AssessmentGroupInput(decimal Weight, IReadOnlyList<AssessmentInput> Items);

/// <summary>A course that is graded on another scale than its programme (a UK module in a German programme).</summary>
public sealed record CourseScaleOverride(GradeScale Scale, decimal PassMark);

/// <summary>
/// Everything the calculation needs to know about one course, as plain data (no entities, no
/// I/O). The caller maps its own types to this. <see cref="OverrideGrade"/> is the final grade
/// entered on the course (today's <c>CourseGoal.Grade</c>) and wins over any derived grade.
/// </summary>
/// <param name="CourseId">Identifies the course in the result.</param>
/// <param name="Ects">Credits; the weight in the programme average. 0 is allowed.</param>
/// <param name="Semester">1-based semester, matched against the scheme's period weights.</param>
/// <param name="IsArchived">An archived course never counts in the programme average.</param>
/// <param name="ScaleOverride">The course's own scale and pass mark, null = the programme's.</param>
/// <param name="PassRuleOverride">The course's own pass rule, null = the programme's.</param>
/// <param name="Assessments">Top-level assessments; may be empty.</param>
/// <param name="Groups">Assessment groups; may be empty.</param>
/// <param name="OverrideGrade">The final grade in the course's scale, or null.</param>
public sealed record CourseGradeInput(
    int CourseId,
    int Ects,
    int Semester,
    bool IsArchived,
    CourseScaleOverride? ScaleOverride,
    PassRule? PassRuleOverride,
    IReadOnlyList<AssessmentInput> Assessments,
    IReadOnlyList<AssessmentGroupInput> Groups,
    decimal? OverrideGrade)
{
    /// <summary>
    /// The credits a grade whose course is not in the catalog counts with - today's behaviour of
    /// <c>StudyMetrics.GradedCourses</c>. The caller that maps such a "orphan" grade uses this.
    /// </summary>
    public const int OrphanEcts = 5;

    /// <summary>
    /// A course that only has a final grade (no assessments) in the programme's scale - what every
    /// course is today. <paramref name="grade"/> null = not graded yet.
    /// </summary>
    public static CourseGradeInput WithFinalGrade(
        int courseId, int ects, int semester, decimal? grade, bool isArchived = false) =>
        new(courseId, ects, semester, isArchived, null, null,
            Array.AsReadOnly(Array.Empty<AssessmentInput>()),
            Array.AsReadOnly(Array.Empty<AssessmentGroupInput>()),
            grade);

    /// <summary>
    /// The scheme that applies to this course: the programme's scheme with the course's own scale,
    /// pass mark and pass rule where it has them. Rounding, aggregation and bands stay the programme's.
    /// </summary>
    public GradingScheme ResolveScheme(GradingScheme programme)
    {
        var scheme = programme;
        if (ScaleOverride is not null)
        {
            scheme = scheme with { Scale = ScaleOverride.Scale, PassMark = ScaleOverride.PassMark };
        }
        if (PassRuleOverride is { } rule)
        {
            scheme = scheme with { PassRule = rule };
        }
        return scheme;
    }
}
