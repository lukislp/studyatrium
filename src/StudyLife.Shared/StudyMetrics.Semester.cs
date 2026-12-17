// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

namespace StudyLife.Shared;

public static partial class StudyMetrics
{
    /// <summary>
    /// The current semester and the courses the user is taking in it. Record class instead of a
    /// value tuple for the same Mono AOT reason as <see cref="CourseHoursResult"/>.
    /// </summary>
    /// <param name="Number">The semester number (CourseDto.Semester).</param>
    /// <param name="Courses">The active (selected, not completed) courses of that semester, in
    /// catalog order.</param>
    public sealed record CurrentSemesterResult(int Number, IReadOnlyList<CourseDto> Courses);

    /// <summary>
    /// The ONE definition of "current semester": the most common semester among the ACTIVE
    /// courses (selected, not completed) of <paramref name="programCourses"/> - more robust than
    /// the maximum, which a single course taken ahead of schedule would skew. Ties go to the more
    /// advanced semester. Selected ids that are not in <paramref name="programCourses"/> (courses
    /// of another study programme) are ignored, so pass the active programme's catalog. Null when
    /// no active course is left (nothing selected, or everything completed). Used by the
    /// statistics page's semester comparison (StatsSummaryBuilder) and the metrics API
    /// (MetricsController, currentSemester).
    /// </summary>
    public static CurrentSemesterResult? CalcCurrentSemester(
        IEnumerable<CourseDto> programCourses, IEnumerable<int> selectedCourseIds, IEnumerable<int> completedCourseIds)
    {
        var activeIds = selectedCourseIds.Except(completedCourseIds).ToHashSet();
        var activeCourses = CourseCatalog.Creditable(programCourses).Where(c => activeIds.Contains(c.Id)).ToList();
        if (activeCourses.Count == 0) return null;

        var number = activeCourses
            .GroupBy(c => c.Semester)
            .OrderByDescending(g => g.Count()).ThenByDescending(g => g.Key)
            .First().Key;
        return new CurrentSemesterResult(number, activeCourses.Where(c => c.Semester == number).ToList());
    }
}
