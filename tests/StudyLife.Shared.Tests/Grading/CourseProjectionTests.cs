// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Shared.Grading;
using static StudyLife.Shared.Tests.Grading.GradingTestData;

namespace StudyLife.Shared.Tests.Grading;

public class CourseProjectionTests
{
    private static readonly GradingScheme De = GradingPresets.Germany;

    // Lower is better: quizzes (20) graded 3.0, exam (80) open. Best possible 1.4, worst 4.6.
    private static CourseGradeInput GermanCourse() =>
        Course(items: [Item(80)], groups: [Group(20, Item(1, 3.0m))]);

    [Fact]
    public void Lower_is_better_required_average()
    {
        var projection = CourseGradeCalculator.Project(GermanCourse(), De, 2.5m);

        Assert.Equal(ProjectionOutcome.Required, projection.Outcome);
        Assert.Equal(2.375m, projection.RequiredAverage);
    }

    [Fact]
    public void Lower_is_better_required_average_reproduces_the_target()
    {
        var projection = CourseGradeCalculator.Project(GermanCourse(), De, 2.5m);
        var filled = Course(items: [Item(80, projection.RequiredAverage)], groups: [Group(20, Item(1, 3.0m))]);
        Assert.Equal(2.5m, CourseGradeCalculator.Calculate(filled, De).Grade);
    }

    [Fact]
    public void Lower_is_better_already_secured()
    {
        // worst case 4.6 still beats 4.7
        var projection = CourseGradeCalculator.Project(GermanCourse(), De, 4.7m);
        Assert.Equal(ProjectionOutcome.AlreadySecured, projection.Outcome);
        Assert.Null(projection.RequiredAverage);
    }

    [Fact]
    public void Lower_is_better_unreachable()
    {
        // best case 1.4 cannot reach 1.3
        var projection = CourseGradeCalculator.Project(GermanCourse(), De, 1.3m);
        Assert.Equal(ProjectionOutcome.Unreachable, projection.Outcome);
        Assert.Null(projection.RequiredAverage);
    }

    private static readonly CourseScaleOverride Pct = new(GradeScale.Percentage, 40m);

    // Higher is better: quizzes (40) graded 50, exam (60) open. Best 80, worst 20.
    private static CourseGradeInput PercentCourse() =>
        Course(items: [Item(60)], groups: [Group(40, Item(1, 50m))], scale: Pct);

    [Fact]
    public void Higher_is_better_required_average() =>
        Assert.Equal(new GradeProjection(ProjectionOutcome.Required, 90m),
            CourseGradeCalculator.Project(PercentCourse(), De, 74m));

    [Fact]
    public void Higher_is_better_already_secured() =>
        Assert.Equal(ProjectionOutcome.AlreadySecured, CourseGradeCalculator.Project(PercentCourse(), De, 15m).Outcome);

    [Fact]
    public void Higher_is_better_unreachable() =>
        Assert.Equal(ProjectionOutcome.Unreachable, CourseGradeCalculator.Project(PercentCourse(), De, 85m).Outcome);

    [Fact]
    public void A_target_exactly_at_the_best_case_needs_the_best_grade() =>
        Assert.Equal(new GradeProjection(ProjectionOutcome.Required, 100m),
            CourseGradeCalculator.Project(PercentCourse(), De, 80m));

    [Fact]
    public void A_target_exactly_at_the_worst_case_is_already_secured() =>
        Assert.Equal(ProjectionOutcome.AlreadySecured, CourseGradeCalculator.Project(PercentCourse(), De, 20m).Outcome);

    [Fact]
    public void Nothing_graded_yet_requires_the_target_itself()
    {
        var course = Course(items: [Item(1), Item(1)]);
        Assert.Equal(new GradeProjection(ProjectionOutcome.Required, 2.0m), CourseGradeCalculator.Project(course, De, 2.0m));
    }

    [Fact]
    public void Everything_graded_has_no_remaining()
    {
        var course = Course(items: [Item(1, 2.0m)]);
        Assert.Equal(ProjectionOutcome.NoRemaining, CourseGradeCalculator.Project(course, De, 1.0m).Outcome);
    }

    [Fact]
    public void A_final_grade_has_no_remaining()
    {
        var course = Course(items: [Item(1)], overrideGrade: 2.0m);
        Assert.Equal(ProjectionOutcome.NoRemaining, CourseGradeCalculator.Project(course, De, 1.0m).Outcome);
    }

    [Fact]
    public void No_assessments_have_no_remaining() =>
        Assert.Equal(ProjectionOutcome.NoRemaining, CourseGradeCalculator.Project(Course(), De, 2.0m).Outcome);

    [Fact]
    public void A_partly_graded_group_leaves_only_its_open_share()
    {
        // 4 equal quizzes of group weight 20 -> 5 each; two graded 1.0. exam 80 graded 2.0. Open: 10 of 100.
        var course = Course(items: [Item(80, 2.0m)], groups: [Group(20, Item(1, 1.0m), Item(1, 1.0m), Item(1), Item(1))]);
        var projection = CourseGradeCalculator.Project(course, De, 2.0m);

        // graded sum 170 over weight 90; need (2.0*100 - 170) / 10 = 3.0 on the open quizzes
        Assert.Equal(new GradeProjection(ProjectionOutcome.Required, 3.0m), projection);
    }
}
