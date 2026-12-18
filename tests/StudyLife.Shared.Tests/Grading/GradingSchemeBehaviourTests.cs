// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Shared.Grading;

namespace StudyLife.Shared.Tests.Grading;

public class GradingSchemeBehaviourTests
{
    // A UK-like percentage scheme built from plain data: nothing here is country specific code.
    private static GradingScheme Uk() => new(
        GradeScale.Percentage,
        40m,
        GradeRounding.HalfUp(0),
        PassRule.EveryAssessment,
        GradeAggregation.CreditWeightedBy(new SemesterWeight(1, 2, 0m), new SemesterWeight(3, 4, 1m), new SemesterWeight(5, 6, 2m)),
        [new ClassificationBand(70, "first"), new ClassificationBand(60, "upper_second"), new ClassificationBand(50, "lower_second"), new ClassificationBand(40, "third")]);

    [Fact]
    public void Uk_like_scheme_is_valid() => Assert.Empty(GradingSchemeRules.Validate(Uk()));

    [Theory]
    [InlineData(85, "first")]
    [InlineData(70, "first")]
    [InlineData(69.9, "upper_second")]
    [InlineData(50, "lower_second")]
    [InlineData(40, "third")]
    public void Classify_picks_the_first_band_reached(double value, string key) =>
        Assert.Equal(key, Uk().Classify((decimal)value)?.LabelKey);

    [Fact]
    public void Classify_below_all_bands_is_null() => Assert.Null(Uk().Classify(39m));

    [Fact]
    public void Classify_on_lower_is_better_scale()
    {
        var scheme = GradingPresets.Germany with
        {
            Bands = [new ClassificationBand(1.5m, "distinction"), new ClassificationBand(2.5m, "merit")],
        };
        Assert.Empty(GradingSchemeRules.Validate(scheme));
        Assert.Equal("distinction", scheme.Classify(1.5m)?.LabelKey);
        Assert.Equal("merit", scheme.Classify(2.0m)?.LabelKey);
        Assert.Null(scheme.Classify(3.0m));
    }

    [Fact]
    public void IsPassing_higher_is_better()
    {
        var uk = Uk();
        Assert.True(uk.IsPassing(40m));
        Assert.False(uk.IsPassing(39.9m));
    }

    [Fact]
    public void Scheme_converts_to_german_with_its_pass_mark() =>
        Assert.Equal(2.5m, Uk().ToGermanGrade(70m));
}
