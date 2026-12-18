// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Shared;

namespace StudyLife.Shared.Tests;

/// <summary>
/// <see cref="StudyMetrics.CalcAverageGrade"/> is the one definition every caller uses: which
/// goals count (graded, not archived) and how they are weighted (ECTS).
/// </summary>
public class CalcAverageGradeTests
{
    private static CourseDto Course(int id, int ects, bool archived = false) =>
        new() { Id = id, Ects = ects, Name = $"K{id}", ArchivedAt = archived ? new DateTime(2026, 1, 1) : null };

    private static CourseGoalDto Goal(int courseId, decimal? grade, bool completed = false) =>
        new() { CourseId = courseId, Grade = grade, CompletedAt = completed ? new DateTime(2026, 2, 1) : null };

    [Fact]
    public void NoGoals_ReturnsNull()
    {
        Assert.Null(StudyMetrics.CalcAverageGrade(Array.Empty<CourseGoalDto>(), new[] { Course(1, 5) }));
    }

    [Fact]
    public void OnlyUngradedGoals_ReturnsNull()
    {
        Assert.Null(StudyMetrics.CalcAverageGrade(new[] { Goal(1, null, completed: true) }, new[] { Course(1, 5) }));
    }

    [Fact]
    public void WeightsEachGradeWithTheEctsOfItsCourse()
    {
        // (1.0*5 + 3.0*10) / 15
        var result = StudyMetrics.CalcAverageGrade(
            new[] { Goal(1, 1.0m), Goal(2, 3.0m) }, new[] { Course(1, 5), Course(2, 10) });

        Assert.Equal(35m / 15m, result);
    }

    [Fact]
    public void ArchivedCoursesDoNotCount()
    {
        var result = StudyMetrics.CalcAverageGrade(
            new[] { Goal(1, 1.0m), Goal(2, 5.0m) }, new[] { Course(1, 5), Course(2, 30, archived: true) });

        Assert.Equal(1.0m, result);
    }

    [Fact]
    public void ACourseDoesNotNeedToBeCompletedToCount()
    {
        var result = StudyMetrics.CalcAverageGrade(new[] { Goal(1, 2.0m, completed: false) }, new[] { Course(1, 5) });

        Assert.Equal(2.0m, result);
    }

    [Fact]
    public void GoalWithoutCourse_CountsWithFiveEcts()
    {
        var result = StudyMetrics.CalcAverageGrade(
            new[] { Goal(1, 1.0m), Goal(99, 2.0m) }, new[] { Course(1, 5) });

        Assert.Equal(1.5m, result);
    }

    [Fact]
    public void ZeroEctsEverywhere_FallsBackToTheUnweightedMean()
    {
        var result = StudyMetrics.CalcAverageGrade(
            new[] { Goal(1, 1.0m), Goal(2, 2.0m) }, new[] { Course(1, 0), Course(2, 0) });

        Assert.Equal(1.5m, result);
    }

    [Fact]
    public void ResultIsNotRounded()
    {
        // Rounding is a display concern (FormatGrade), the average itself stays exact.
        var result = StudyMetrics.CalcAverageGrade(
            new[] { Goal(1, 1.0m), Goal(2, 2.0m) }, new[] { Course(1, 5), Course(2, 10) });

        Assert.Equal(25m / 15m, result);
        Assert.Equal("1,67", StudyMetrics.FormatGrade(result!.Value));
    }
}
