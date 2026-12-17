// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Shared;

namespace StudyLife.Shared.Tests;

/// <summary>
/// An archived course counts only towards study time and streaks: ECTS, the forecast, the
/// current semester and the grade average ignore it, while the hours stay in the study-time stats.
/// </summary>
public class ArchivedCourseExclusionTests
{
    private static readonly DateTime Now = new(2026, 7, 13, 12, 0, 0);

    private static CourseDto Course(int id, int semester, int ects, bool archived = false) =>
        new() { Id = id, Semester = semester, Ects = ects, Name = $"K{id}", ArchivedAt = archived ? Now.AddDays(-1) : null };

    private static CourseDto[] Courses() => new[] { Course(1, 1, 5), Course(2, 2, 10), Course(3, 6, 30, archived: true) };

    [Fact]
    public void TotalEcts_IgnoresArchivedCourses()
    {
        Assert.Equal(15, CourseCatalog.CalcTotalEcts(Courses(), new Dictionary<string, int>()));
    }

    [Fact]
    public void EctsEarned_IgnoresACompletedArchivedCourse()
    {
        Assert.Equal(5, CourseCatalog.CalcEctsEarned(Courses(), new[] { 1, 3 }, new Dictionary<string, int>()));
    }

    [Fact]
    public void CreditableCompletedIds_DropsArchivedIds()
    {
        var ids = CourseCatalog.CreditableCompletedIds(Courses(), new[] { 1, 3 });

        Assert.Equal(new[] { 1 }, ids.ToArray());
    }

    [Fact]
    public void GradedCourses_SkipsGoalsOfArchivedCourses()
    {
        var goals = new[]
        {
            new CourseGoalDto { CourseId = 1, Grade = 1.0m },
            new CourseGoalDto { CourseId = 3, Grade = 5.0m },
            new CourseGoalDto { CourseId = 2, Grade = null },
        };

        var graded = StudyMetrics.GradedCourses(goals, Courses());

        var only = Assert.Single(graded);
        Assert.Equal(1.0m, only.Grade);
        Assert.Equal(5, only.Ects);
        Assert.Equal(1.0m, StudyMetrics.CalcWeightedAverageGrade(graded));
    }

    [Fact]
    public void Forecast_SpreadsTheRemainingEctsOverTheCreditableSemestersOnly()
    {
        var withArchived = StudyMetrics.CalcForecast(15, 0, Courses(), 25, 30, Array.Empty<StudySessionDto>(), Now);
        var withoutArchived = StudyMetrics.CalcForecast(15, 0, Courses().Where(c => c.ArchivedAt == null).ToList(), 25, 30, Array.Empty<StudySessionDto>(), Now);

        Assert.True(withArchived.Available);
        Assert.Equal(withoutArchived.BaselineWeeksNeeded, withArchived.BaselineWeeksNeeded);
        // Two creditable semesters, not six: 15 ECTS over 2 semesters = 52 weeks.
        Assert.Equal(52.0, withArchived.BaselineWeeksNeeded);
    }

    [Fact]
    public void Forecast_WithOnlyArchivedCourses_IsUnavailable()
    {
        var onlyArchived = new[] { Course(3, 6, 30, archived: true) };

        var result = StudyMetrics.CalcForecast(0, 0, onlyArchived, 25, 30, Array.Empty<StudySessionDto>(), Now);

        Assert.False(result.Available);
    }

    [Fact]
    public void CurrentSemester_IgnoresArchivedCourses()
    {
        var result = StudyMetrics.CalcCurrentSemester(Courses(), new[] { 2, 3 }, Array.Empty<int>());

        Assert.NotNull(result);
        Assert.Equal(2, result!.Number);
        Assert.Equal(new[] { 2 }, result.Courses.Select(c => c.Id).ToArray());

        Assert.Null(StudyMetrics.CalcCurrentSemester(Courses(), new[] { 3 }, Array.Empty<int>()));
    }

    [Fact]
    public void CourseHours_StillIncludeTheStudyTimeOfAnArchivedCourse()
    {
        var sessions = new[]
        {
            new StudySessionDto { CourseId = 3, StartTime = Now.AddDays(-2), EndTime = Now.AddDays(-2).AddHours(2), IsCompleted = true },
        };

        var hours = StudyMetrics.CalcCourseHours(Courses(), new[] { 3 }, Array.Empty<int>(), sessions, Now);

        var row = Assert.Single(hours);
        Assert.Equal(3, row.Course.Id);
        Assert.Equal(2.0, row.Hours);
    }

    [Fact]
    public void IsArchived_FollowsTheTimestamp()
    {
        Assert.True(CourseCatalog.IsArchived(Course(3, 1, 5, archived: true)));
        Assert.False(CourseCatalog.IsArchived(Course(1, 1, 5)));
    }
}
