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
        Assert.Equal(["de", "ch"], GradingPresets.All.Select(p => p.Id).ToArray());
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
    public void Preset_lists_are_read_only()
    {
        var weights = (IList<SemesterWeight>)GradingPresets.Germany.Aggregation.PeriodWeights;
        Assert.Throws<NotSupportedException>(() => weights.Add(new SemesterWeight(1, 2, 1)));
    }
}
