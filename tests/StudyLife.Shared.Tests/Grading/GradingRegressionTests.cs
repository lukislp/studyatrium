// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Shared.Grading;

namespace StudyLife.Shared.Tests.Grading;

/// <summary>
/// The regression guarantee of the grading calculation: with the Germany preset, no assessments
/// and the entered grades as overrides, the programme average equals
/// <see cref="StudyMetrics.CalcAverageGrade"/> exactly, for the same inputs.
/// </summary>
public class GradingRegressionTests
{
    private static CourseDto Course(int id, int ects, int semester = 1, bool archived = false) =>
        new() { Id = id, Ects = ects, Semester = semester, Name = $"K{id}", ArchivedAt = archived ? new DateTime(2026, 1, 1) : null };

    private static CourseGoalDto Goal(int courseId, decimal? grade) =>
        new() { CourseId = courseId, Grade = grade };

    /// <summary>The mapping the later wiring does: one input per goal, orphan goals with 5 credits.</summary>
    private static List<CourseGradeInput> Map(IReadOnlyList<CourseGoalDto> goals, IReadOnlyList<CourseDto> courses)
    {
        var byId = new Dictionary<int, CourseDto>();
        foreach (var course in courses) byId.TryAdd(course.Id, course);
        var inputs = new List<CourseGradeInput>();
        foreach (var goal in goals)
        {
            inputs.Add(byId.TryGetValue(goal.CourseId, out var course)
                ? CourseGradeInput.WithFinalGrade(course.Id, course.Ects, course.Semester, goal.Grade, CourseCatalog.IsArchived(course))
                : CourseGradeInput.WithFinalGrade(goal.CourseId, CourseGradeInput.OrphanEcts, 1, goal.Grade));
        }
        return inputs;
    }

    private static void AssertSame(IReadOnlyList<CourseGoalDto> goals, IReadOnlyList<CourseDto> courses)
    {
        // The frozen pre-scheme calculation is the oracle; the public entry point, the calculator
        // wired through ProgrammeGrades and the bare calculator must all reproduce it exactly.
        var expected = LegacyAverageGrade.Calc(goals, courses);
        Assert.Equal(expected, StudyMetrics.CalcAverageGrade(goals, courses));
        Assert.Equal(expected, ProgrammeGrades.Calculate(goals, courses, GradingContext.Germany).GermanAverage);
        Assert.Equal(expected, ProgrammeGrades.Calculate(goals, courses).NativeAverage);
        Assert.Equal(expected, ProgrammeGradeCalculator.Calculate(Map(goals, courses), GradingPresets.Germany).Grade);
    }

    [Fact]
    public void No_goals() => AssertSame([], [Course(1, 5)]);

    [Fact]
    public void Only_ungraded_goals() => AssertSame([Goal(1, null)], [Course(1, 5)]);

    [Fact]
    public void Plain_ects_weighting() =>
        AssertSame([Goal(1, 1.0m), Goal(2, 3.0m)], [Course(1, 5), Course(2, 10)]);

    [Fact]
    public void Archived_courses_are_skipped() =>
        AssertSame([Goal(1, 1.0m), Goal(2, 4.0m)], [Course(1, 5), Course(2, 10, archived: true)]);

    [Fact]
    public void Only_archived_courses() =>
        AssertSame([Goal(1, 1.0m)], [Course(1, 5, archived: true)]);

    [Fact]
    public void Orphan_goal_counts_with_five_credits() =>
        AssertSame([Goal(1, 1.0m), Goal(99, 3.0m)], [Course(1, 10)]);

    [Fact]
    public void Zero_ects_everywhere_falls_back_to_the_mean() =>
        AssertSame([Goal(1, 1.0m), Goal(2, 2.0m), Goal(3, 4.0m)], [Course(1, 0), Course(2, 0), Course(3, 0)]);

    [Fact]
    public void Zero_ects_course_among_others() =>
        AssertSame([Goal(1, 1.0m), Goal(2, 5.0m)], [Course(1, 5), Course(2, 0)]);

    [Fact]
    public void A_failed_grade_counts() =>
        AssertSame([Goal(1, 1.7m), Goal(2, 5.0m)], [Course(1, 6), Course(2, 6)]);

    [Fact]
    public void Several_goals_for_one_course() =>
        AssertSame([Goal(1, 1.3m), Goal(1, 2.7m), Goal(2, 3.3m)], [Course(1, 5), Course(2, 7)]);

    [Fact]
    public void Awkward_decimals() =>
        AssertSame([Goal(1, 1.333m), Goal(2, 2.667m), Goal(3, 3.1415m)], [Course(1, 3), Course(2, 7), Course(3, 11)]);

    [Fact]
    public void Many_pseudo_random_data_sets()
    {
        var random = new Random(20261218);
        for (var run = 0; run < 300; run++)
        {
            var courseCount = random.Next(0, 12);
            var courses = new List<CourseDto>();
            for (var i = 1; i <= courseCount; i++)
            {
                courses.Add(Course(i, random.Next(0, 4) == 0 ? 0 : random.Next(1, 16), random.Next(1, 9), random.Next(0, 5) == 0));
            }
            var goals = new List<CourseGoalDto>();
            var goalCount = random.Next(0, 16);
            for (var i = 0; i < goalCount; i++)
            {
                decimal? grade = random.Next(0, 5) == 0 ? null : Math.Round(1m + (decimal)random.NextDouble() * 4m, random.Next(1, 4));
                // some ids point to no course (orphans)
                goals.Add(Goal(random.Next(1, courseCount + 4), grade));
            }
            AssertSame(goals, courses);
        }
    }

    [Fact]
    public void The_regression_holds_when_the_grades_are_derived_from_a_single_full_weight_assessment()
    {
        // A course whose only assessment carries the grade gives the same average as the entered grade.
        var courses = new[] { Course(1, 5), Course(2, 10) };
        var goals = new[] { Goal(1, 1.7m), Goal(2, 2.3m) };
        var inputs = new List<CourseGradeInput>
        {
            new(1, 5, 1, false, null, null, [new AssessmentInput(100m, 1.7m)], [], null),
            new(2, 10, 1, false, null, null, [], [new AssessmentGroupInput(1m, [new AssessmentInput(1m, 2.3m)])], null),
        };

        Assert.Equal(
            LegacyAverageGrade.Calc(goals, courses),
            ProgrammeGradeCalculator.Calculate(inputs, GradingPresets.Germany).Grade);
    }
}
