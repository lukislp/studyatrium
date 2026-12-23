// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Shared.Grading;

namespace StudyLife.Shared.Tests.Grading;

public class GradeScaleTests
{
    [Theory]
    [InlineData(1.0, true)]
    [InlineData(2.37, true)]
    [InlineData(5.0, true)]
    [InlineData(0.9, false)]
    [InlineData(5.1, false)]
    public void German_scale_accepts_only_1_to_5(double value, bool valid) =>
        Assert.Equal(valid, GradeScale.German.IsValidValue((decimal)value));

    [Theory]
    [InlineData(0, true)]
    [InlineData(100, true)]
    [InlineData(-1, false)]
    [InlineData(101, false)]
    public void Percentage_accepts_0_to_100(int value, bool valid) =>
        Assert.Equal(valid, GradeScale.Percentage.IsValidValue(value));

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(0.5, false)]
    [InlineData(2, false)]
    public void PassFail_accepts_only_0_and_1(double value, bool valid) =>
        Assert.Equal(valid, GradeScale.PassFail.IsValidValue((decimal)value));

    [Fact]
    public void Points_scale_uses_its_own_range()
    {
        var scale = GradeScale.Points(0, 15, higherIsBetter: true);
        Assert.True(scale.IsValidValue(15));
        Assert.False(scale.IsValidValue(16));
        Assert.Equal(GradeScaleKind.Points, scale.Kind);
    }

    [Fact]
    public void Best_and_worst_follow_the_direction()
    {
        Assert.Equal(1.0m, GradeScale.German.Best);
        Assert.Equal(5.0m, GradeScale.German.Worst);
        Assert.Equal(100m, GradeScale.Percentage.Best);
        Assert.Equal(0m, GradeScale.Percentage.Worst);
    }

    [Fact]
    public void Lower_is_better_scale_compares_correctly()
    {
        var scale = GradeScale.German;
        Assert.True(scale.IsBetter(1.3m, 2.0m));
        Assert.False(scale.IsBetter(2.0m, 1.3m));
        Assert.False(scale.IsBetter(2.0m, 2.0m));
        Assert.True(scale.Compare(1.3m, 2.0m) > 0);
        Assert.True(scale.Compare(3.0m, 2.0m) < 0);
        Assert.Equal(0, scale.Compare(2.0m, 2.0m));
    }

    [Fact]
    public void Higher_is_better_scale_compares_correctly()
    {
        var scale = GradeScale.Percentage;
        Assert.True(scale.IsBetter(70, 60));
        Assert.False(scale.IsBetter(60, 70));
        Assert.True(scale.Compare(70, 60) > 0);
        Assert.True(scale.Compare(50, 60) < 0);
        Assert.Equal(0, scale.Compare(60, 60));
    }

    [Theory]
    [InlineData(1.0, 1.0)]
    [InlineData(3.0, 0.5)]
    [InlineData(5.0, 0.0)]
    [InlineData(6.0, 0.0)]
    [InlineData(0.0, 1.0)]
    public void Normalize_german_is_0_worst_to_1_best_and_clamped(double value, double expected) =>
        Assert.Equal((decimal)expected, GradeScale.German.Normalize((decimal)value));

    [Theory]
    [InlineData(0, 0.0)]
    [InlineData(25, 0.25)]
    [InlineData(100, 1.0)]
    [InlineData(150, 1.0)]
    [InlineData(-5, 0.0)]
    public void Normalize_percentage_is_value_over_100_and_clamped(int value, double expected) =>
        Assert.Equal((decimal)expected, GradeScale.Percentage.Normalize(value));

    [Fact]
    public void Normalize_degenerate_scale_is_1() =>
        Assert.Equal(1m, GradeScale.Points(5, 5, true).Normalize(5));

    // The modified Bavarian formula N = 1 + 3 * (Nmax - Nd) / (Nmax - Nmin), clamped to 1..5.
    [Theory]
    [InlineData(100, 50, 1.0)]   // best value
    [InlineData(50, 50, 4.0)]    // exactly the pass mark
    [InlineData(70, 50, 2.8)]
    [InlineData(75, 50, 2.5)]
    [InlineData(40, 50, 4.6)]    // below the pass mark, still unclamped
    [InlineData(0, 50, 5.0)]     // 7.0 clamped to 5.0
    [InlineData(105, 50, 1.0)]   // 0.7 clamped to 1.0 (out-of-range input)
    public void Percentage_to_german_grade(int value, int passMark, double expected) =>
        Assert.Equal((decimal)expected, GradeScale.Percentage.ToGermanGrade(value, passMark));

    [Theory]
    [InlineData(15, 5, 1.0)]
    [InlineData(5, 5, 4.0)]
    [InlineData(10, 5, 2.5)]
    [InlineData(0, 5, 5.0)]
    public void Higher_is_better_points_to_german_grade(int value, int passMark, double expected) =>
        Assert.Equal((decimal)expected, GradeScale.Points(0, 15, true).ToGermanGrade(value, passMark));

    [Fact]
    public void Lower_is_better_points_to_german_grade()
    {
        var scale = GradeScale.Points(1, 10, higherIsBetter: false);
        Assert.Equal(1.0m, scale.ToGermanGrade(1, 6));
        Assert.Equal(2.2m, scale.ToGermanGrade(3, 6));
        Assert.Equal(4.0m, scale.ToGermanGrade(6, 6));
        Assert.Equal(5.0m, scale.ToGermanGrade(10, 6));
    }

    [Fact]
    public void German_scale_converts_to_itself_clamped()
    {
        Assert.Equal(2.3m, GradeScale.German.ToGermanGrade(2.3m, 4.0m));
        Assert.Equal(1.0m, GradeScale.German.ToGermanGrade(0.5m, 4.0m));
        Assert.Equal(5.0m, GradeScale.German.ToGermanGrade(6m, 4.0m));
    }

    [Fact]
    public void PassFail_and_pass_mark_equal_to_best_have_no_conversion()
    {
        Assert.Null(GradeScale.PassFail.ToGermanGrade(1, 1));
        Assert.Null(GradeScale.Percentage.ToGermanGrade(80, 100));
    }

    [Theory]
    [InlineData("de", "1.3")]
    [InlineData("uk", "65")]
    [InlineData("ch", "5.0")]
    public void The_example_grade_follows_the_preset_scale(string presetId, string expected)
    {
        Assert.True(GradingPresets.TryGet(presetId, out var scheme));

        var example = scheme.Scale.ExampleValue;

        // Written with the decimals it carries: "5.0", not "5"; "65", not "65.0".
        Assert.Equal(expected, example.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.True(scheme.Scale.IsValidValue(example));
        Assert.True(scheme.IsPassing(example));
    }

    [Fact]
    public void The_example_grade_of_other_scales_is_a_good_valid_value()
    {
        Assert.Equal(1m, GradeScale.PassFail.ExampleValue);
        // Lower is better: a fifth of the range above the best.
        Assert.Equal("2.0", GradeScale.Points(1m, 6m, false).ExampleValue.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal("12.0", GradeScale.Points(0m, 15m, true).ExampleValue.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }
}
