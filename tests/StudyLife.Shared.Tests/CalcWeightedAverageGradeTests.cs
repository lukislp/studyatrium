// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Shared;

namespace StudyLife.Shared.Tests;

/// <summary>The ECTS weighting of <see cref="StudyMetrics.CalcAverageGrade"/>, one (grade, credits) pair per course.</summary>
public class CalcWeightedAverageGradeTests
{
    private static decimal? Average(params (decimal Grade, int Ects)[] pairs)
    {
        var courses = new List<CourseDto>();
        var goals = new List<CourseGoalDto>();
        for (var i = 0; i < pairs.Length; i++)
        {
            courses.Add(new CourseDto { Id = i + 1, Ects = pairs[i].Ects, Name = $"K{i + 1}" });
            goals.Add(new CourseGoalDto { CourseId = i + 1, Grade = pairs[i].Grade });
        }
        return StudyMetrics.CalcAverageGrade(goals, courses);
    }

    [Fact]
    public void EmptyInput_ReturnsNull() => Assert.Null(Average());

    [Fact]
    public void SingleCourse_ReturnsItsGrade() => Assert.Equal(2.0m, Average((2.0m, 5)));

    [Fact]
    public void MultipleCourses_ReturnsEctsWeightedAverage()
    {
        // (1.0*5 + 3.0*10) / 15 = 35/15 = 2.333...
        var result = Average((1.0m, 5), (3.0m, 10));

        Assert.NotNull(result);
        Assert.Equal(35.0m / 15.0m, result!.Value);
    }

    [Fact]
    public void ZeroTotalEcts_FallsBackToUnweightedAverage() =>
        Assert.Equal(2.0m, Average((1.0m, 0), (3.0m, 0)));

    [Fact]
    public void MixOfZeroAndNonZeroEcts_UsesEctsWeightingWhenSumPositive() =>
        // Sum of Ects = 5 (only the first course carries weight), so weighting path is used:
        // (1.0*5 + 4.0*0) / 5 = 1.0
        Assert.Equal(1.0m, Average((1.0m, 5), (4.0m, 0)));

    [Fact]
    public void AllSameGrade_ReturnsThatGradeRegardlessOfWeights() =>
        Assert.Equal(2.5m, Average((2.5m, 5), (2.5m, 10), (2.5m, 30)));
}
