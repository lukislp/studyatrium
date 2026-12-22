// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Shared.Grading;
using static StudyLife.Shared.Tests.Grading.GradingTestData;

namespace StudyLife.Shared.Tests.Grading;

public class ProgrammeGradeCalculatorTests
{
    private static readonly GradingScheme De = GradingPresets.Germany;

    private static CourseGradeInput Graded(int id, decimal? grade, int ects = 5, int semester = 1, bool archived = false) =>
        CourseGradeInput.WithFinalGrade(id, ects, semester, grade, archived);

    private static ProgrammeGradeResult Calc(GradingScheme scheme, params CourseGradeInput[] courses) =>
        ProgrammeGradeCalculator.Calculate(courses, scheme);

    [Fact]
    public void No_courses_have_no_average()
    {
        var result = Calc(De);
        Assert.Null(result.Grade);
        Assert.Null(result.GermanGrade);
        Assert.Null(result.Band);
        Assert.Empty(result.Courses);
    }

    [Fact]
    public void Courses_are_weighted_by_ects() =>
        Assert.Equal(35m / 15m, Calc(De, Graded(1, 1.0m, 5), Graded(2, 3.0m, 10)).Grade);

    [Fact]
    public void A_failed_grade_still_counts()
    {
        var result = Calc(De, Graded(1, 1.0m), Graded(2, 5.0m));
        Assert.Equal(3.0m, result.Grade);
    }

    [Fact]
    public void Archived_and_ungraded_courses_do_not_count()
    {
        var result = Calc(De, Graded(1, 2.0m), Graded(2, 1.0m, archived: true), Graded(3, null));

        Assert.Equal(2.0m, result.Grade);
        Assert.Equal(AverageExclusion.None, result.Courses[0].Exclusion);
        Assert.Equal(AverageExclusion.Archived, result.Courses[1].Exclusion);
        Assert.Equal(AverageExclusion.NoGrade, result.Courses[2].Exclusion);
    }

    [Fact]
    public void Provisional_courses_do_not_count()
    {
        var provisional = Course(id: 2, items: [Item(1, 1.0m), Item(1)]);
        var result = Calc(De, Graded(1, 3.0m), provisional);

        Assert.Equal(3.0m, result.Grade);
        Assert.Equal(AverageExclusion.Provisional, result.Courses[1].Exclusion);
    }

    [Fact]
    public void A_completed_derived_course_counts()
    {
        var derived = Course(id: 2, items: [Item(1, 1.0m), Item(1, 2.0m)]);
        Assert.Equal(2.25m, Calc(De, Graded(1, 3.0m), derived).Grade);
    }

    [Fact]
    public void An_override_on_a_provisional_course_counts()
    {
        var overridden = Course(id: 2, items: [Item(1)], overrideGrade: 1.0m);
        Assert.Equal(2.0m, Calc(De, Graded(1, 3.0m), overridden).Grade);
    }

    [Fact]
    public void Zero_total_ects_fall_back_to_the_plain_mean() =>
        Assert.Equal(2.0m, Calc(De, Graded(1, 1.0m, 0), Graded(2, 3.0m, 0)).Grade);

    [Fact]
    public void A_zero_ects_course_does_not_move_a_weighted_average() =>
        Assert.Equal(1.0m, Calc(De, Graded(1, 1.0m, 5), Graded(2, 5.0m, 0)).Grade);

    [Fact]
    public void Semester_weights_multiply_the_credits()
    {
        var scheme = Percentage(GradeAggregation.CreditWeightedBy(new SemesterWeight(1, 2, 1m), new SemesterWeight(3, 4, 2m)));
        var result = Calc(scheme, Graded(1, 60m, 5, 1), Graded(2, 90m, 5, 3));

        // (60*5*1 + 90*5*2) / (5*1 + 5*2)
        Assert.Equal(1200m / 15m, result.Grade);
    }

    [Fact]
    public void A_semester_range_with_weight_zero_is_excluded()
    {
        var scheme = Percentage(GradeAggregation.CreditWeightedBy(new SemesterWeight(1, 2, 0m), new SemesterWeight(3, 4, 1m)));
        var result = Calc(scheme, Graded(1, 10m, 5, 1), Graded(2, 70m, 5, 3), Graded(3, 80m, 5, 4));

        Assert.Equal(75m, result.Grade);
        Assert.Equal(AverageExclusion.ZeroSemesterWeight, result.Courses[0].Exclusion);
    }

    [Fact]
    public void A_semester_outside_every_range_is_excluded()
    {
        var scheme = Percentage(GradeAggregation.CreditWeightedBy(new SemesterWeight(1, 2, 1m)));
        var result = Calc(scheme, Graded(1, 60m, 5, 1), Graded(2, 99m, 5, 5));

        Assert.Equal(60m, result.Grade);
        Assert.Equal(AverageExclusion.OutsideSemesterWeights, result.Courses[1].Exclusion);
    }

    [Fact]
    public void Only_zero_weighted_semesters_give_a_flagged_preview_without_a_band()
    {
        var scheme = Percentage(GradeAggregation.CreditWeightedBy(new SemesterWeight(1, 2, 0m), new SemesterWeight(3, 4, 1m)));
        var result = Calc(scheme, Graded(1, 50m, 5, 1));
        Assert.Equal(50m, result.Grade);
        Assert.True(result.IsProvisional);
        Assert.Null(result.Band);
    }

    [Fact]
    public void Programme_rounding_applies_to_the_average()
    {
        var scheme = WithRounding(GradeRounding.HalfUp(1));
        Assert.Equal(2.3m, Calc(scheme, Graded(1, 2.0m), Graded(2, 2.5m)).Grade);
    }

    [Fact]
    public void The_result_carries_the_german_grade_and_the_band()
    {
        var result = Calc(Percentage(), Graded(1, 65m));

        Assert.Equal(65m, result.Grade);
        Assert.Equal(2.75m, result.GermanGrade);
        Assert.Equal("upper_second", result.Band?.LabelKey);
    }

    [Fact]
    public void An_average_below_every_band_has_no_band() =>
        Assert.Null(Calc(Percentage(), Graded(1, 30m)).Band);

    [Fact]
    public void The_band_follows_the_rounded_grade()
    {
        var scheme = Percentage(rounding: GradeRounding.HalfUp(0));
        Assert.Equal("first", Calc(scheme, Graded(1, 69.6m)).Band?.LabelKey);
    }

    [Fact]
    public void A_pass_fail_course_never_counts()
    {
        var passFail = Course(id: 2, overrideGrade: 1m, scale: new CourseScaleOverride(GradeScale.PassFail, 1m));
        var result = Calc(De, Graded(1, 2.0m), passFail);

        Assert.Equal(2.0m, result.Grade);
        Assert.Equal(AverageExclusion.NotNumeric, result.Courses[1].Exclusion);
    }

    [Fact]
    public void A_pass_fail_programme_has_no_numeric_average()
    {
        var scheme = GradingPresets.Germany with { Scale = GradeScale.PassFail, PassMark = 1m };
        Assert.Null(Calc(scheme, Graded(1, 1m)).Grade);
    }

    [Fact]
    public void A_percentage_course_is_converted_into_a_german_programme_via_the_german_grade()
    {
        var scale = new CourseScaleOverride(GradeScale.Percentage, 40m);
        // 100 -> 1.0, 40 -> 4.0, 70 -> 2.5 (modified Bavarian formula)
        Assert.Equal(1.0m, Calc(De, Course(overrideGrade: 100m, scale: scale)).Grade);
        Assert.Equal(4.0m, Calc(De, Course(overrideGrade: 40m, scale: scale)).Grade);
        Assert.Equal(2.5m, Calc(De, Course(overrideGrade: 70m, scale: scale)).Grade);
    }

    [Fact]
    public void A_points_course_is_converted_into_a_german_programme()
    {
        var scale = new CourseScaleOverride(GradeScale.Points(0m, 15m, true), 5m);
        Assert.Equal(2.5m, Calc(De, Course(overrideGrade: 10m, scale: scale)).Grade);
    }

    [Fact]
    public void A_german_course_is_converted_into_a_percentage_programme()
    {
        var german = new CourseScaleOverride(GradeScale.German, 4.0m);
        Assert.Equal(70m, Calc(Percentage(), Course(overrideGrade: 2.5m, scale: german)).Grade);
    }

    [Fact]
    public void Mixed_scales_average_in_the_programme_scale()
    {
        var pct = new CourseScaleOverride(GradeScale.Percentage, 40m);
        var result = Calc(De, Course(id: 1, overrideGrade: 2.0m), Course(id: 2, overrideGrade: 70m, scale: pct));

        Assert.Equal(2.25m, result.Grade);
        Assert.Equal(2.5m, result.Courses[1].GradeInProgrammeScale);
    }

    [Fact]
    public void A_course_that_cannot_be_pivoted_is_excluded()
    {
        // pass mark equal to the best value: no German conversion
        var scale = new CourseScaleOverride(GradeScale.Percentage, 100m);
        var result = Calc(De, Graded(1, 2.0m), Course(id: 2, overrideGrade: 100m, scale: scale));

        Assert.Equal(2.0m, result.Grade);
        Assert.Equal(AverageExclusion.NoConversion, result.Courses[1].Exclusion);
    }

    [Fact]
    public void Same_scale_and_pass_mark_is_not_converted()
    {
        // an out-of-range German value stays as entered (no clamp)
        Assert.Equal(0.7m, Calc(De, Graded(1, 0.7m)).Grade);
    }
}
