// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Shared.Grading;

namespace StudyLife.Shared.Tests.Grading;

public class GradingPresetsTests
{
    [Fact]
    public void Germany_is_valid() =>
        Assert.Empty(GradingSchemeRules.Validate(GradingPresets.Germany));

    [Fact]
    public void Every_preset_is_valid_and_has_a_unique_id()
    {
        var ids = new HashSet<string>();
        foreach (var preset in GradingPresets.All)
        {
            Assert.True(ids.Add(preset.Id), $"duplicate preset id {preset.Id}");
            Assert.Empty(GradingSchemeRules.Validate(preset.Scheme));
        }
    }

    [Fact]
    public void Germany_reproduces_todays_behaviour()
    {
        var de = GradingPresets.Germany;
        Assert.Equal(GradeScaleKind.GermanGrade, de.Scale.Kind);
        Assert.Equal(4.0m, de.PassMark);
        Assert.Equal(RoundingMode.None, de.Rounding.Mode);
        Assert.Equal(1.2345678m, de.Rounding.Apply(1.2345678m));
        Assert.Equal(PassRule.AverageOnly, de.PassRule);
        Assert.Equal(AggregationKind.CreditWeighted, de.Aggregation.Kind);
        Assert.Empty(de.Aggregation.PeriodWeights);
        Assert.Empty(de.Bands);
    }

    [Fact]
    public void Lookup_by_id()
    {
        Assert.True(GradingPresets.TryGet("de", out var scheme));
        Assert.Same(GradingPresets.Germany, scheme);
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("DE")]
    [InlineData("")]
    [InlineData(null)]
    public void Lookup_of_unknown_id_fails(string? id)
    {
        Assert.False(GradingPresets.TryGet(id, out var scheme));
        Assert.Null(scheme);
    }

    [Fact]
    public void Germany_pass_and_classify_behaviour()
    {
        var de = GradingPresets.Germany;
        Assert.True(de.IsPassing(4.0m));
        Assert.True(de.IsPassing(1.0m));
        Assert.False(de.IsPassing(4.3m));
        Assert.Null(de.Classify(1.0m));
        Assert.Equal(1.7m, de.ToGermanGrade(1.7m));
    }

    [Fact]
    public void Switzerland_is_valid_and_registered_after_Germany()
    {
        Assert.Empty(GradingSchemeRules.Validate(GradingPresets.Switzerland));
        Assert.Equal(["de", "ch"], GradingPresets.All.Select(p => p.Id).Take(2).ToArray());
        Assert.True(GradingPresets.TryGet(GradingPresets.SwitzerlandId, out var scheme));
        Assert.Same(GradingPresets.Switzerland, scheme);
    }

    [Fact]
    public void Switzerland_is_the_one_to_six_points_scale()
    {
        var ch = GradingPresets.Switzerland;
        Assert.Equal(GradeScale.Points(1m, 6m, true), ch.Scale);
        Assert.Equal(6m, ch.Scale.Best);
        Assert.Equal(1m, ch.Scale.Worst);
        Assert.Equal(4m, ch.PassMark);
        Assert.Equal(GradeRounding.HalfUp(2), ch.Rounding);
        Assert.Equal(PassRule.AverageOnly, ch.PassRule);
        Assert.Equal(AggregationKind.CreditWeighted, ch.Aggregation.Kind);
        Assert.Empty(ch.Aggregation.PeriodWeights);
        Assert.Empty(ch.Bands);
    }

    [Fact]
    public void Switzerland_credit_weighted_average_is_rounded_and_passes()
    {
        var ch = GradingPresets.Switzerland;
        var result = ProgrammeGradeCalculator.Calculate(
            [
                GradingTestData.Course(overrideGrade: 5.0m, id: 1, ects: 6),
                GradingTestData.Course(overrideGrade: 4.5m, id: 2, ects: 3),
            ],
            ch);
        Assert.Equal(4.83m, result.Grade);
        Assert.True(ch.IsPassing(result.Grade!.Value));
    }

    [Fact]
    public void Switzerland_pass_mark_and_german_conversion()
    {
        var ch = GradingPresets.Switzerland;
        Assert.True(ch.IsPassing(4.0m));
        Assert.False(ch.IsPassing(3.75m));
        Assert.Equal(2.5m, ch.ToGermanGrade(5.0m));
        Assert.Equal(1.0m, ch.ToGermanGrade(6.0m));
        Assert.Equal(4.0m, ch.ToGermanGrade(4.0m));
    }

    [Fact]
    public void UnitedKingdom_is_valid_and_registered_after_Switzerland()
    {
        Assert.Empty(GradingSchemeRules.Validate(GradingPresets.UnitedKingdom));
        Assert.Equal(["de", "ch", "uk"], GradingPresets.All.Select(p => p.Id).ToArray());
        Assert.True(GradingPresets.TryGet(GradingPresets.UnitedKingdomId, out var scheme));
        Assert.Same(GradingPresets.UnitedKingdom, scheme);
    }

    [Fact]
    public void UnitedKingdom_is_percentage_pass_40_with_year_weights_and_honours_bands()
    {
        var uk = GradingPresets.UnitedKingdom;
        Assert.Equal(GradeScale.Percentage, uk.Scale);
        Assert.Equal(40m, uk.PassMark);
        Assert.Equal(GradeRounding.HalfUp(0), uk.Rounding);
        Assert.Equal(PassRule.AverageOnly, uk.PassRule);
        Assert.Equal(AggregationKind.CreditWeighted, uk.Aggregation.Kind);
        Assert.Equal(
            [new SemesterWeight(1, 2, 0m), new SemesterWeight(3, 12, 1m)],
            uk.Aggregation.PeriodWeights.ToArray());
        Assert.Equal(
            [(70m, "first"), (60m, "upper_second"), (50m, "lower_second"), (40m, "third")],
            uk.Bands.Select(b => (b.Threshold, b.LabelKey)).ToArray());
        Assert.All(uk.Bands, b => Assert.False(b.IsUserBand));
    }

    [Theory]
    [InlineData(70, "first")]
    [InlineData(69, "upper_second")]
    [InlineData(60, "upper_second")]
    [InlineData(59, "lower_second")]
    [InlineData(50, "lower_second")]
    [InlineData(49, "third")]
    [InlineData(40, "third")]
    public void UnitedKingdom_classifies_at_the_honours_boundaries(int mark, string key)
    {
        Assert.Equal(key, GradingPresets.UnitedKingdom.Classify(mark)!.LabelKey);
    }

    [Fact]
    public void UnitedKingdom_below_40_fails_and_has_no_band()
    {
        var uk = GradingPresets.UnitedKingdom;
        Assert.False(uk.IsPassing(39m));
        Assert.True(uk.IsPassing(40m));
        Assert.Null(uk.Classify(39m));
    }

    // University of Southampton, MEng Mechanical Engineering with Aerospace, year 1 (credits = CATS).
    // Module marks are the weighted component marks rounded half up to a whole percent:
    //   FEEG1002 (30): 0.2 * 72 + 0.8 * 60 = 14.4 + 48.0 = 62.4 -> 62
    //   FEEG1003 (15): 58                                      -> 58
    //   FEEG1004 (15): 0.3 * 65 + 0.7 * 55 = 19.5 + 38.5 = 58.0 -> 58
    //   FEEG1203 (15): 0.7 * 68 + 0.3 * 80 = 47.6 + 24.0 = 71.6 -> 72
    //   FEEG1204 (15): 0.2 * 70 + 0.6 * 62 + 0.2 * 90 = 14 + 37.2 + 18 = 69.2 -> 69
    //   MATH1054 (15): 0.2 * 75 + 0.8 * 48 = 15 + 38.4 = 53.4  -> 53
    //   SESM1016 (15): 66                                      -> 66
    //   MATH1061 (0 credits): pass/fail workshop, passed, not part of the average.
    // Credit-weighted year average: (62*30 + 58*15 + 58*15 + 72*15 + 69*15 + 53*15 + 66*15) / 120
    //   = (1860 + 870 + 870 + 1080 + 1035 + 795 + 990) / 120 = 7500 / 120 = 62.5 -> 63 (half up) -> upper second.
    private static CourseGradeInput Module(
        int id, int credits, int semester, params (decimal Weight, decimal Mark)[] components) =>
        GradingTestData.Course(
            items: components.Select(c => GradingTestData.Item(c.Weight, c.Mark)).ToArray(),
            id: id, ects: credits, semester: semester);

    private static CourseGradeInput[] SouthamptonYearOne() =>
    [
        Module(1002, 30, 1, (20, 72), (80, 60)),
        Module(1003, 15, 1, (100, 58)),
        Module(1004, 15, 2, (30, 65), (70, 55)),
        Module(1203, 15, 2, (70, 68), (30, 80)),
        Module(1204, 15, 2, (20, 70), (60, 62), (20, 90)),
        Module(1054, 15, 1, (20, 75), (80, 48)),
        Module(1016, 15, 1, (100, 66)),
        GradingTestData.Course(
            overrideGrade: 1m, id: 1061, ects: 0, semester: 1,
            scale: new CourseScaleOverride(GradeScale.PassFail, 1m)),
    ];

    [Fact]
    public void UnitedKingdom_Southampton_year_one_module_marks_and_year_average()
    {
        // Year 1 on its own, counted like a year with weight 1 (plain credit weighting, preset otherwise).
        var yearOne = GradingPresets.UnitedKingdom with { Aggregation = GradeAggregation.CreditWeighted };
        var result = ProgrammeGradeCalculator.Calculate(SouthamptonYearOne(), yearOne);

        Assert.Equal(
            [62m, 58m, 58m, 72m, 69m, 53m, 66m, 1m],
            result.Courses.Select(c => c.Course.Grade!.Value).ToArray());
        Assert.All(result.Courses.Take(7), c => Assert.Equal(PassStatus.Passed, c.Course.Pass));
        Assert.Equal(PassStatus.Passed, result.Courses[7].Course.Pass);
        Assert.Equal(AverageExclusion.NotNumeric, result.Courses[7].Exclusion);

        Assert.Equal(63m, result.Grade);
        Assert.Equal("upper_second", result.Band!.LabelKey);
    }

    [Fact]
    public void UnitedKingdom_year_one_weighs_zero_until_a_year_two_result_exists()
    {
        var uk = GradingPresets.UnitedKingdom;

        // Only year 1: nothing counts yet, so the plain credit-weighted average (62.5 -> 63) is shown as a
        // flagged preview, without a classification.
        var alone = ProgrammeGradeCalculator.Calculate(SouthamptonYearOne(), uk);
        Assert.Equal(63m, alone.Grade);
        Assert.True(alone.IsProvisional);
        Assert.Null(alone.Band);
        Assert.All(alone.Courses.Take(7), c => Assert.Equal(AverageExclusion.ZeroSemesterWeight, c.Exclusion));

        // Year 2 (semesters 3-4) has a result: it alone decides, year 1 is ignored. 80 is a First.
        var withYearTwo = SouthamptonYearOne().Append(
            GradingTestData.Course(overrideGrade: 80m, id: 2001, ects: 30, semester: 3)).ToArray();
        var result = ProgrammeGradeCalculator.Calculate(withYearTwo, uk);
        Assert.Equal(80m, result.Grade);
        Assert.False(result.IsProvisional);
        Assert.Equal("first", result.Band!.LabelKey);
        Assert.Equal(AverageExclusion.None, result.Courses[^1].Exclusion);
        Assert.All(result.Courses.Take(7), c => Assert.Equal(AverageExclusion.ZeroSemesterWeight, c.Exclusion));
        // The year 1 module marks themselves are unchanged.
        Assert.Equal(62m, result.Courses[0].Course.Grade);
    }

    [Fact]
    public void Zero_weight_preview_uses_the_unweighted_mean_when_all_credits_are_zero()
    {
        var uk = GradingPresets.UnitedKingdom;
        var result = ProgrammeGradeCalculator.Calculate(
            [
                GradingTestData.Course(overrideGrade: 60m, id: 1, ects: 0, semester: 1),
                GradingTestData.Course(overrideGrade: 71m, id: 2, ects: 0, semester: 2),
            ],
            uk);
        Assert.Equal(66m, result.Grade); // (60 + 71) / 2 = 65.5, half up
        Assert.True(result.IsProvisional);
        Assert.Null(result.Band);
    }

    [Fact]
    public void Zero_weight_preview_ignores_courses_without_a_grade_and_gives_null_when_nothing_is_graded()
    {
        var uk = GradingPresets.UnitedKingdom;
        Assert.Null(ProgrammeGradeCalculator.Calculate([GradingTestData.Course(id: 1, semester: 1)], uk).Grade);
        var empty = ProgrammeGradeCalculator.Calculate([], uk);
        Assert.Null(empty.Grade);
        Assert.False(empty.IsProvisional);
    }

    [Fact]
    public void Germany_and_Switzerland_results_are_never_provisional_and_unchanged()
    {
        var de = ProgrammeGradeCalculator.Calculate(
            [GradingTestData.Course(overrideGrade: 1.0m, id: 1, ects: 6), GradingTestData.Course(overrideGrade: 2.0m, id: 2, ects: 3)],
            GradingPresets.Germany);
        Assert.Equal(1.33333333333333333333333333m, decimal.Round(de.Grade!.Value, 26));
        Assert.False(de.IsProvisional);

        var ch = ProgrammeGradeCalculator.Calculate(
            [GradingTestData.Course(overrideGrade: 5.0m, id: 1, ects: 6), GradingTestData.Course(overrideGrade: 4.5m, id: 2, ects: 3)],
            GradingPresets.Switzerland);
        Assert.Equal(4.83m, ch.Grade);
        Assert.False(ch.IsProvisional);

        Assert.Null(ProgrammeGradeCalculator.Calculate([], GradingPresets.Germany).Grade);
    }

    [Fact]
    public void Preset_lists_are_read_only()
    {
        var weights = (IList<SemesterWeight>)GradingPresets.Germany.Aggregation.PeriodWeights;
        Assert.Throws<NotSupportedException>(() => weights.Add(new SemesterWeight(1, 2, 1)));
    }
}
