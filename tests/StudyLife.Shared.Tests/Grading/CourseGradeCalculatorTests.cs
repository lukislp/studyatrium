// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Shared.Grading;
using static StudyLife.Shared.Tests.Grading.GradingTestData;

namespace StudyLife.Shared.Tests.Grading;

public class CourseGradeCalculatorTests
{
    private static readonly GradingScheme De = GradingPresets.Germany;

    private static CourseGradeResult Calc(CourseGradeInput course, GradingScheme? scheme = null) =>
        CourseGradeCalculator.Calculate(course, scheme ?? De);

    [Fact]
    public void A_group_is_one_weighted_unit()
    {
        // exam 3.0 (weight 80), quizzes 1.0 and 2.0 inside a group of weight 20: group mean 1.5.
        var result = Calc(Course(
            items: [Item(80, 3.0m)],
            groups: [Group(20, Item(1, 1.0m), Item(1, 2.0m))]));

        Assert.Equal((80m * 3.0m + 20m * 1.5m) / 100m, result.Grade);
        Assert.Equal(GradeSource.Derived, result.Source);
        Assert.Equal(1m, result.Coverage);
        Assert.False(result.IsProvisional);
    }

    [Fact]
    public void Items_inside_a_group_use_their_own_weights()
    {
        // group mean = (3*1.0 + 1*2.0) / 4 = 1.25; course = (80*2.0 + 20*1.25) / 100
        var result = Calc(Course(
            items: [Item(80, 2.0m)],
            groups: [Group(20, Item(3, 1.0m), Item(1, 2.0m))]));

        Assert.Equal(1.85m, result.Grade);
    }

    [Fact]
    public void Weights_are_relative_and_need_not_sum_to_100() =>
        Assert.Equal(Calc(Course(items: [Item(1, 1.0m), Item(3, 3.0m)])).Grade,
            Calc(Course(items: [Item(25, 1.0m), Item(75, 3.0m)])).Grade);

    [Fact]
    public void Group_items_without_weights_count_equally()
    {
        var result = Calc(Course(groups: [Group(10, Item(0, 1.0m), Item(0, 3.0m))]));
        Assert.Equal(2.0m, result.Grade);
    }

    [Fact]
    public void Top_level_assessments_without_weights_count_equally()
    {
        var result = Calc(Course(items: [Item(0, 1.0m), Item(0, 2.0m)]));
        Assert.Equal(1.5m, result.Grade);
    }

    [Fact]
    public void A_zero_weight_group_does_not_move_the_grade_when_others_have_weight()
    {
        var result = Calc(Course(items: [Item(1, 2.0m)], groups: [Group(0, Item(1, 5.0m))]));
        Assert.Equal(2.0m, result.Grade);
    }

    [Fact]
    public void Negative_weights_count_as_zero_and_empty_groups_are_ignored()
    {
        var result = Calc(Course(items: [Item(-5, 5.0m), Item(1, 2.0m)], groups: [Group(50)]));
        Assert.Equal(2.0m, result.Grade);
        Assert.Equal(1m, result.Coverage);
    }

    [Fact]
    public void Coverage_is_the_graded_share_of_the_total_weight()
    {
        // exam (80) open, quizzes group (20) fully graded
        var result = Calc(Course(items: [Item(80)], groups: [Group(20, Item(1, 1.0m), Item(1, 1.0m))]));

        Assert.Equal(0.2m, result.Coverage);
        Assert.Equal(1.0m, result.Grade);
        Assert.True(result.IsProvisional);
        Assert.Equal(GradeSource.Derived, result.Source);
    }

    [Fact]
    public void A_partly_graded_group_counts_its_graded_share()
    {
        // 4 equal quizzes in a group of weight 20 -> 5 each; two graded (1.0): 10 of 20.
        var result = Calc(Course(
            items: [Item(80, 2.0m)],
            groups: [Group(20, Item(1, 1.0m), Item(1, 1.0m), Item(1), Item(1))]));

        Assert.Equal(0.9m, result.Coverage);
        Assert.Equal(170m / 90m, result.Grade);
        Assert.True(result.IsProvisional);
    }

    [Fact]
    public void Nothing_graded_gives_no_grade()
    {
        var result = Calc(Course(items: [Item(1), Item(1)]));

        Assert.Null(result.Grade);
        Assert.Equal(GradeSource.None, result.Source);
        Assert.Equal(0m, result.Coverage);
        Assert.True(result.IsProvisional);
        Assert.Equal(PassStatus.Undecided, result.Pass);
    }

    [Fact]
    public void A_course_without_assessments_or_override_has_no_grade()
    {
        var result = Calc(Course());
        Assert.Null(result.Grade);
        Assert.Equal(GradeSource.None, result.Source);
    }

    [Fact]
    public void Rounding_is_applied_to_the_course_grade_only()
    {
        // group mean 1.05 (not rounded); course = (50*1.0 + 50*1.05)/100 = 1.025 -> 1.0.
        // Rounding the group mean first would give 1.1 and then 1.05 -> 1.1.
        var course = Course(items: [Item(50, 1.0m)], groups: [Group(50, Item(1, 1.0m), Item(1, 1.1m))]);
        Assert.Equal(1.0m, Calc(course, WithRounding(GradeRounding.HalfUp(1))).Grade);
        Assert.Equal(1.025m, Calc(course).Grade);
    }

    [Fact]
    public void Rounding_modes_differ()
    {
        var course = Course(items: [Item(1, 2.0m), Item(1, 1.9m)]);
        Assert.Equal(1.95m, Calc(course).Grade);
        Assert.Equal(2.0m, Calc(course, WithRounding(GradeRounding.HalfUp(1))).Grade);
        Assert.Equal(1.9m, Calc(course, WithRounding(GradeRounding.Truncate(1))).Grade);
    }

    [Fact]
    public void Rounding_does_not_touch_an_override()
    {
        var result = Calc(Course(overrideGrade: 1.77m), WithRounding(GradeRounding.HalfUp(0)));
        Assert.Equal(1.77m, result.Grade);
    }

    [Fact]
    public void Average_only_passes_on_the_course_grade()
    {
        var result = Calc(Course(items: [Item(1, 5.0m), Item(1, 3.0m)]));
        Assert.Equal(4.0m, result.Grade);
        Assert.Equal(PassStatus.Passed, result.Pass);
    }

    [Fact]
    public void Average_only_fails_below_the_pass_mark()
    {
        var result = Calc(Course(items: [Item(1, 5.0m), Item(1, 4.0m)]));
        Assert.Equal(PassStatus.Failed, result.Pass);
    }

    [Fact]
    public void Pass_is_judged_on_the_rounded_grade()
    {
        // 4.04 rounds to 4.0 -> passed under half-up(1)
        var course = Course(items: [Item(1, 4.08m), Item(1, 4.0m)]);
        Assert.Equal(PassStatus.Passed, Calc(course, WithRounding(GradeRounding.HalfUp(1))).Pass);
        Assert.Equal(PassStatus.Failed, Calc(course).Pass);
    }

    [Fact]
    public void Every_assessment_fails_when_one_item_fails_despite_a_good_average()
    {
        var result = Calc(Course(items: [Item(1, 5.0m), Item(1, 1.0m)]), WithPassRule(PassRule.EveryAssessment));
        Assert.Equal(3.0m, result.Grade);
        Assert.Equal(PassStatus.Failed, result.Pass);
    }

    [Fact]
    public void Every_assessment_checks_the_items_inside_groups()
    {
        var result = Calc(
            Course(items: [Item(1, 1.0m)], groups: [Group(1, Item(1, 5.0m), Item(1, 1.0m))]),
            WithPassRule(PassRule.EveryAssessment));
        Assert.Equal(PassStatus.Failed, result.Pass);
    }

    [Fact]
    public void Every_assessment_passes_when_all_pass()
    {
        var result = Calc(Course(items: [Item(1, 4.0m), Item(1, 2.0m)]), WithPassRule(PassRule.EveryAssessment));
        Assert.Equal(PassStatus.Passed, result.Pass);
    }

    [Fact]
    public void Open_assessments_leave_the_pass_decision_open()
    {
        var course = Course(items: [Item(1, 2.0m), Item(1)]);
        Assert.Equal(PassStatus.Undecided, Calc(course).Pass);
        Assert.Equal(PassStatus.Undecided, Calc(course, WithPassRule(PassRule.EveryAssessment)).Pass);
    }

    [Fact]
    public void Under_average_only_a_failed_graded_item_does_not_decide_a_provisional_course() =>
        Assert.Equal(PassStatus.Undecided, Calc(Course(items: [Item(1, 5.0m), Item(1)])).Pass);

    [Fact]
    public void Under_every_assessment_a_failed_item_decides_early()
    {
        var result = Calc(Course(items: [Item(1, 5.0m), Item(1)]), WithPassRule(PassRule.EveryAssessment));
        Assert.True(result.IsProvisional);
        Assert.Equal(PassStatus.Failed, result.Pass);
    }

    [Fact]
    public void The_override_wins_over_derived_grades_and_is_never_provisional()
    {
        var result = Calc(Course(items: [Item(1, 5.0m), Item(1)], overrideGrade: 2.0m));

        Assert.Equal(2.0m, result.Grade);
        Assert.Equal(GradeSource.Override, result.Source);
        Assert.False(result.IsProvisional);
        Assert.Equal(1m, result.Coverage);
        Assert.Equal(PassStatus.Passed, result.Pass);
    }

    [Fact]
    public void An_override_decides_the_pass_on_its_own_even_under_every_assessment()
    {
        Assert.Equal(PassStatus.Passed,
            Calc(Course(items: [Item(1, 5.0m)], overrideGrade: 2.0m), WithPassRule(PassRule.EveryAssessment)).Pass);
        Assert.Equal(PassStatus.Failed, Calc(Course(overrideGrade: 5.0m)).Pass);
    }

    [Fact]
    public void A_course_pass_rule_override_beats_the_programme_rule()
    {
        var course = Course(items: [Item(1, 5.0m), Item(1, 1.0m)], passRule: PassRule.EveryAssessment);
        Assert.Equal(PassStatus.Failed, Calc(course).Pass);
    }

    [Fact]
    public void A_course_scale_override_changes_scale_pass_mark_and_direction()
    {
        // A percentage course (pass 40) inside a German programme.
        var scale = new CourseScaleOverride(GradeScale.Percentage, 40m);
        var result = Calc(Course(items: [Item(1, 60m), Item(1, 80m)], scale: scale));

        Assert.Equal(70m, result.Grade);
        Assert.Equal(GradeScale.Percentage, result.Scale);
        Assert.Equal(40m, result.PassMark);
        Assert.Equal(PassStatus.Passed, result.Pass);
        Assert.Equal(PassStatus.Failed, Calc(Course(items: [Item(1, 30m)], scale: scale)).Pass);
    }

    [Fact]
    public void A_zero_weight_failed_item_still_fails_under_every_assessment()
    {
        var course = Course(items: [Item(1, 1.0m), Item(0, 5.0m)]);
        Assert.Equal(PassStatus.Failed, Calc(course, WithPassRule(PassRule.EveryAssessment)).Pass);
    }
}
