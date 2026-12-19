// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

namespace StudyLife.Shared.Grading;

/// <summary>
/// Maps the rows of one course (the assessment DTOs of the API) onto the calculator's plain inputs.
/// The one place that decides "which assessment counts where": the server's grade read model
/// (<c>GradingContextLoader</c>) and the client (the assessment editor's projection, the offline
/// summaries) both come through here, so the numbers cannot drift apart.
/// </summary>
public static class AssessmentInputs
{
    /// <summary>
    /// The top-level assessments and the groups with their items, each in sort order (ties by id).
    /// An assessment whose group is gone counts as top level (the service keeps the reference sound;
    /// this only keeps a stray row from vanishing silently). Groups without items stay in the result:
    /// the calculator ignores them.
    /// </summary>
    public static (IReadOnlyList<AssessmentInput> Top, IReadOnlyList<AssessmentGroupInput> Groups) Build(
        IReadOnlyList<AssessmentDto> assessments, IReadOnlyList<AssessmentGroupDto> groups)
    {
        var groupIds = groups.Select(g => g.Id).ToHashSet();
        var top = assessments
            .Where(a => a.GroupId is not int gid || !groupIds.Contains(gid))
            .OrderBy(a => a.SortOrder).ThenBy(a => a.Id)
            .Select(a => new AssessmentInput(a.Weight, a.Score))
            .ToList();
        var grouped = groups
            .OrderBy(g => g.SortOrder).ThenBy(g => g.Id)
            .Select(g => new AssessmentGroupInput(
                g.Weight,
                assessments.Where(a => a.GroupId == g.Id)
                    .OrderBy(a => a.SortOrder).ThenBy(a => a.Id)
                    .Select(a => new AssessmentInput(a.Weight, a.Score))
                    .ToList()))
            .ToList();
        return (top, grouped);
    }

    /// <summary>
    /// The calculator input of ONE course from its rows: the course's own scale/pass-rule override
    /// (from <see cref="GradingContext.Courses"/>, null = the programme's) and its final grade entered
    /// on the course (null = none; it wins over the assessments, see <see cref="CourseGradeInput"/>).
    /// Credits and semester play no part in a single course's result.
    /// </summary>
    public static CourseGradeInput ForCourse(
        int courseId, CourseGradingData? gradingOverride, CourseAssessmentsDto rows, decimal? finalGrade)
    {
        var (top, groups) = Build(rows.Assessments, rows.Groups);
        return new CourseGradeInput(courseId, 0, 1, false,
            gradingOverride?.ScaleOverride, gradingOverride?.PassRuleOverride, top, groups, finalGrade);
    }
}
