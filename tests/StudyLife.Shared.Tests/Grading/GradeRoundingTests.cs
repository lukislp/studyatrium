// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Shared.Grading;

namespace StudyLife.Shared.Tests.Grading;

public class GradeRoundingTests
{
    [Fact]
    public void None_leaves_the_value_untouched() =>
        Assert.Equal(2.3456789m, GradeRounding.None.Apply(2.3456789m));

    [Theory]
    [InlineData(1.25, 1, 1.3)]
    [InlineData(1.24, 1, 1.2)]
    [InlineData(1.99, 1, 2.0)]
    [InlineData(1.5, 0, 2.0)]
    public void HalfUp_rounds_halves_away_from_zero(double value, int decimals, double expected) =>
        Assert.Equal((decimal)expected, GradeRounding.HalfUp(decimals).Apply((decimal)value));

    [Theory]
    [InlineData(1.29, 1, 1.2)]
    [InlineData(1.99, 1, 1.9)]
    [InlineData(1.99, 0, 1.0)]
    [InlineData(1.2345, 3, 1.234)]
    public void Truncate_cuts_surplus_decimals(double value, int decimals, double expected) =>
        Assert.Equal((decimal)expected, GradeRounding.Truncate(decimals).Apply((decimal)value));
}
