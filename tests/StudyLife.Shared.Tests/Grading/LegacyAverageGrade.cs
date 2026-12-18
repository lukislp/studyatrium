// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

namespace StudyLife.Shared.Tests.Grading;

/// <summary>
/// The direct average calculation the app used before grades went through the grading scheme
/// (<c>StudyMetrics.GradedCourses</c> + <c>CalcWeightedAverageGrade</c>), kept verbatim as an
/// independent oracle: the regression tests assert that <see cref="StudyMetrics.CalcAverageGrade"/>
/// and the grade calculation reproduce it for the Germany preset without assessments. It is test
/// code on purpose - production has exactly one implementation.
/// </summary>
internal static class LegacyAverageGrade
{
    public readonly record struct GradedCourse(decimal Grade, int Ects);

    public static List<GradedCourse> GradedCourses(IEnumerable<CourseGoalDto> goals, IEnumerable<CourseDto> courses)
    {
        var byId = new Dictionary<int, CourseDto>();
        foreach (var course in courses) byId.TryAdd(course.Id, course);
        var result = new List<GradedCourse>();
        foreach (var goal in goals)
        {
            if (!goal.Grade.HasValue) continue;
            if (byId.TryGetValue(goal.CourseId, out var course))
            {
                if (CourseCatalog.IsArchived(course)) continue;
                result.Add(new GradedCourse(goal.Grade.Value, course.Ects));
            }
            else
            {
                result.Add(new GradedCourse(goal.Grade.Value, 5));
            }
        }
        return result;
    }

    public static decimal? CalcWeightedAverageGrade(IEnumerable<GradedCourse> gradedCourses)
    {
        var grades = gradedCourses.ToList();
        if (grades.Count == 0) return null;
        var totalEcts = grades.Sum(g => g.Ects);
        return totalEcts > 0
            ? grades.Sum(g => g.Grade * g.Ects) / totalEcts
            : grades.Average(g => g.Grade);
    }

    public static decimal? Calc(IEnumerable<CourseGoalDto> goals, IEnumerable<CourseDto> courses) =>
        CalcWeightedAverageGrade(GradedCourses(goals, courses));
}
