// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Shared.Grading;

namespace StudyLife.Shared.Tests.Grading;

public class GradeScaleInverseTests
{
    [Theory]
    [InlineData(1.0, 100)]
    [InlineData(4.0, 40)]
    [InlineData(2.5, 70)]
    public void Percentage_inverse_maps_the_anchor_points(double german, double expected) =>
        Assert.Equal((decimal)expected, GradeScale.Percentage.FromGermanGrade((decimal)german, 40m));

    [Fact]
    public void Lower_is_better_points_scale_inverts_correctly()
    {
        // A lower-better 1 (best) .. 10 scale, pass mark 5.
        var scale = GradeScale.Points(1m, 10m, higherIsBetter: false);
        Assert.Equal(1m, scale.FromGermanGrade(1.0m, 5m));
        Assert.Equal(5m, scale.FromGermanGrade(4.0m, 5m));
        Assert.Equal(6m, scale.FromGermanGrade(4.75m, 5m));
    }

    [Fact]
    public void Result_is_clamped_into_the_scale()
    {
        // 5.0 with pass mark 10 would be 100 - 4*90/3 = -20: clamped to the scale's minimum.
        Assert.Equal(0m, GradeScale.Percentage.FromGermanGrade(5.0m, 10m));
    }

    [Theory]
    [InlineData(100)]
    [InlineData(85.5)]
    [InlineData(70)]
    [InlineData(55)]
    [InlineData(40)]
    [InlineData(30)]
    [InlineData(20)]
    public void Round_trip_percentage(double value)
    {
        var scale = GradeScale.Percentage;
        var german = scale.ToGermanGrade((decimal)value, 40m)!.Value;
        Assert.Equal((decimal)value, scale.FromGermanGrade(german, 40m));
    }

    [Theory]
    [InlineData(15, 5)]
    [InlineData(12, 5)]
    [InlineData(5, 5)]
    [InlineData(2, 5)]
    public void Round_trip_points_higher_better(double value, double passMark)
    {
        var scale = GradeScale.Points(0m, 15m, true);
        var german = scale.ToGermanGrade((decimal)value, (decimal)passMark)!.Value;
        Assert.Equal((decimal)value, scale.FromGermanGrade(german, (decimal)passMark));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(6)]
    public void Round_trip_points_lower_better(double value)
    {
        var scale = GradeScale.Points(1m, 10m, false);
        var german = scale.ToGermanGrade((decimal)value, 5m)!.Value;
        Assert.Equal((decimal)value, scale.FromGermanGrade(german, 5m));
    }

    [Fact]
    public void German_scale_returns_the_grade_clamped() =>
        Assert.Equal(5.0m, GradeScale.German.FromGermanGrade(6m, 4m));

    [Fact]
    public void Pass_fail_and_pass_mark_at_the_best_value_have_no_inverse()
    {
        Assert.Null(GradeScale.PassFail.FromGermanGrade(2m, 1m));
        Assert.Null(GradeScale.Percentage.FromGermanGrade(2m, 100m));
    }
}
