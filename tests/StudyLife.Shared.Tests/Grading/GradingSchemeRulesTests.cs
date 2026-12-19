// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Shared.Grading;

namespace StudyLife.Shared.Tests.Grading;

public class GradingSchemeRulesTests
{
    private static readonly GradingScheme Valid = GradingPresets.Germany;

    private static GradingScheme Pct(
        decimal passMark = 40m,
        GradeRounding? rounding = null,
        GradeAggregation? aggregation = null,
        IReadOnlyList<ClassificationBand>? bands = null) =>
        new(GradeScale.Percentage, passMark, rounding ?? GradeRounding.None,
            PassRule.AverageOnly, aggregation ?? GradeAggregation.CreditWeighted, bands ?? []);

    private static void AssertSingle(GradingScheme scheme, GradingSchemeErrorCode code, string field)
    {
        var errors = GradingSchemeRules.Validate(scheme);
        var error = Assert.Single(errors);
        Assert.Equal(code, error.Code);
        Assert.Equal(field, error.Field);
    }

    private static bool Has(GradingScheme scheme, GradingSchemeErrorCode code) =>
        GradingSchemeRules.Validate(scheme).Any(e => e.Code == code);

    [Fact]
    public void Valid_scheme_has_no_errors()
    {
        Assert.Empty(GradingSchemeRules.Validate(Valid));
        Assert.True(GradingSchemeRules.IsValid(Valid));
    }

    [Fact]
    public void Null_scheme_throws() =>
        Assert.Throws<ArgumentNullException>(() => GradingSchemeRules.Validate(null!));

    // --- scale and pass mark ---

    [Theory]
    [InlineData(5, 5)]
    [InlineData(10, 0)]
    public void Points_scale_needs_min_below_max(int min, int max)
    {
        var scheme = Valid with { Scale = GradeScale.Points(min, max, true), PassMark = min };
        AssertSingle(scheme, GradingSchemeErrorCode.ScaleRangeInvalid, "scale.max");
    }

    [Fact]
    public void Fixed_scale_kind_must_be_canonical()
    {
        var wrongRange = Valid with { Scale = new GradeScale(GradeScaleKind.GermanGrade, 1m, 6m, false) };
        AssertSingle(wrongRange, GradingSchemeErrorCode.ScaleNotCanonical, "scale");

        var wrongDirection = Valid with { Scale = new GradeScale(GradeScaleKind.GermanGrade, 1m, 5m, true) };
        Assert.True(Has(wrongDirection, GradingSchemeErrorCode.ScaleNotCanonical));

        var pct = Pct() with { Scale = new GradeScale(GradeScaleKind.Percentage, 0m, 120m, true) };
        Assert.True(Has(pct, GradingSchemeErrorCode.ScaleNotCanonical));
    }

    [Theory]
    [InlineData(0.9)]
    [InlineData(5.5)]
    public void Pass_mark_must_be_inside_the_scale(double passMark) =>
        AssertSingle(Valid with { PassMark = (decimal)passMark }, GradingSchemeErrorCode.PassMarkOutsideScale, "passMark");

    [Fact]
    public void Pass_mark_may_sit_on_the_worst_value() =>
        Assert.Empty(GradingSchemeRules.Validate(Valid with { PassMark = 5.0m }));

    [Fact]
    public void Pass_mark_must_differ_from_the_best_value()
    {
        AssertSingle(Valid with { PassMark = 1.0m }, GradingSchemeErrorCode.PassMarkEqualsBest, "passMark");
        AssertSingle(Pct(passMark: 100m), GradingSchemeErrorCode.PassMarkEqualsBest, "passMark");
    }

    [Fact]
    public void PassFail_needs_pass_mark_1()
    {
        var ok = new GradingScheme(GradeScale.PassFail, 1m, GradeRounding.None, PassRule.AverageOnly, GradeAggregation.CreditWeighted, []);
        Assert.Empty(GradingSchemeRules.Validate(ok));
        AssertSingle(ok with { PassMark = 0m }, GradingSchemeErrorCode.PassMarkNotPass, "passMark");
    }

    [Fact]
    public void Unknown_enum_values_are_reported()
    {
        var kind = Valid with { Scale = Valid.Scale with { Kind = (GradeScaleKind)99 } };
        AssertSingle(kind, GradingSchemeErrorCode.UnknownValue, "scale.kind");
        AssertSingle(Valid with { PassRule = (PassRule)99 }, GradingSchemeErrorCode.UnknownValue, "passRule");
        AssertSingle(Valid with { Rounding = new GradeRounding((RoundingMode)99, 0) }, GradingSchemeErrorCode.UnknownValue, "rounding.mode");
        AssertSingle(
            Valid with { Aggregation = GradeAggregation.CreditWeighted with { Kind = (AggregationKind)99 } },
            GradingSchemeErrorCode.UnknownValue, "aggregation.kind");
    }

    [Fact]
    public void Missing_parts_are_reported_not_thrown()
    {
        AssertSingle(Valid with { Scale = null! }, GradingSchemeErrorCode.MissingValue, "scale");
        AssertSingle(Valid with { Rounding = null! }, GradingSchemeErrorCode.MissingValue, "rounding");
        AssertSingle(Valid with { Aggregation = null! }, GradingSchemeErrorCode.MissingValue, "aggregation");
        AssertSingle(Valid with { Bands = null! }, GradingSchemeErrorCode.MissingValue, "bands");
        AssertSingle(
            Valid with { Aggregation = GradeAggregation.CreditWeighted with { PeriodWeights = null! } },
            GradingSchemeErrorCode.MissingValue, "aggregation.periodWeights");
    }

    // --- rounding ---

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    public void Rounding_decimals_0_to_3_are_valid(int decimals)
    {
        Assert.Empty(GradingSchemeRules.Validate(Valid with { Rounding = GradeRounding.HalfUp(decimals) }));
        Assert.Empty(GradingSchemeRules.Validate(Valid with { Rounding = GradeRounding.Truncate(decimals) }));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(4)]
    public void Rounding_decimals_outside_0_to_3_are_invalid(int decimals) =>
        AssertSingle(Valid with { Rounding = GradeRounding.Truncate(decimals) },
            GradingSchemeErrorCode.RoundingDecimalsOutOfRange, "rounding.decimals");

    [Fact]
    public void No_rounding_must_not_carry_decimals() =>
        AssertSingle(Valid with { Rounding = new GradeRounding(RoundingMode.None, 2) },
            GradingSchemeErrorCode.RoundingNoneWithDecimals, "rounding.decimals");

    // --- period weights ---

    private static GradingScheme WithWeights(params SemesterWeight[] weights) =>
        Pct(aggregation: GradeAggregation.CreditWeightedBy(weights));

    [Fact]
    public void Year_weights_with_a_zero_first_year_are_valid() =>
        Assert.Empty(GradingSchemeRules.Validate(
            WithWeights(new SemesterWeight(1, 2, 0m), new SemesterWeight(3, 4, 1m), new SemesterWeight(5, 6, 2m))));

    [Theory]
    [InlineData(0, 2)]
    [InlineData(3, 2)]
    public void Weight_range_must_be_sound(int first, int last) =>
        AssertSingle(WithWeights(new SemesterWeight(first, last, 1m)),
            GradingSchemeErrorCode.WeightRangeInvalid, "aggregation.periodWeights[0]");

    [Fact]
    public void Negative_weight_is_invalid() =>
        AssertSingle(WithWeights(new SemesterWeight(1, 2, -1m), new SemesterWeight(3, 4, 1m)),
            GradingSchemeErrorCode.WeightNegative, "aggregation.periodWeights[0].weight");

    [Fact]
    public void Weights_that_are_all_zero_are_invalid() =>
        AssertSingle(WithWeights(new SemesterWeight(1, 2, 0m), new SemesterWeight(3, 4, 0m)),
            GradingSchemeErrorCode.WeightsAllZero, "aggregation.periodWeights");

    [Fact]
    public void Overlapping_ranges_are_invalid() =>
        AssertSingle(WithWeights(new SemesterWeight(1, 4, 1m), new SemesterWeight(4, 6, 2m)),
            GradingSchemeErrorCode.WeightRangesOverlap, "aggregation.periodWeights[1]");

    [Fact]
    public void Touching_ranges_do_not_overlap() =>
        Assert.Empty(GradingSchemeRules.Validate(WithWeights(new SemesterWeight(1, 3, 1m), new SemesterWeight(4, 6, 2m))));

    // --- bands ---

    [Fact]
    public void Bands_are_valid_when_strictly_worsening_in_the_scale_direction()
    {
        Assert.Empty(GradingSchemeRules.Validate(Pct(bands: [new ClassificationBand(70, "first"), new ClassificationBand(60, "second")])));
        Assert.Empty(GradingSchemeRules.Validate(Valid with { Bands = [new ClassificationBand(1.5m, "a"), new ClassificationBand(2.5m, "b")] }));
    }

    [Fact]
    public void Band_threshold_must_be_inside_the_scale()
    {
        AssertSingle(Pct(bands: [new ClassificationBand(101, "first")]), GradingSchemeErrorCode.BandOutsideScale, "bands[0].threshold");
        AssertSingle(Valid with { Bands = [new ClassificationBand(0.5m, "first")] }, GradingSchemeErrorCode.BandOutsideScale, "bands[0].threshold");
    }

    [Fact]
    public void Bands_must_be_strictly_ordered_best_first()
    {
        AssertSingle(Pct(bands: [new ClassificationBand(60, "second"), new ClassificationBand(70, "first")]),
            GradingSchemeErrorCode.BandsNotStrictlyOrdered, "bands[1].threshold");
        AssertSingle(Pct(bands: [new ClassificationBand(60, "a"), new ClassificationBand(60, "b")]),
            GradingSchemeErrorCode.BandsNotStrictlyOrdered, "bands[1].threshold");
        AssertSingle(Valid with { Bands = [new ClassificationBand(2.5m, "a"), new ClassificationBand(1.5m, "b")] },
            GradingSchemeErrorCode.BandsNotStrictlyOrdered, "bands[1].threshold");
    }

    [Theory]
    [InlineData("")]
    [InlineData("First")]
    [InlineData("two words")]
    [InlineData("ü")]
    public void Band_label_key_must_be_a_stable_key(string key) =>
        AssertSingle(Pct(bands: [new ClassificationBand(70, key)]), GradingSchemeErrorCode.BandLabelKeyInvalid, "bands[0].labelKey");

    [Fact]
    public void Band_label_keys_must_be_unique() =>
        AssertSingle(Pct(bands: [new ClassificationBand(70, "same"), new ClassificationBand(60, "same")]),
            GradingSchemeErrorCode.BandLabelKeyDuplicate, "bands[1].labelKey");

    [Theory]
    [InlineData("2:1")]
    [InlineData("Mit Auszeichnung")]
    [InlineData("Ünïcödé, 1. Klasse!")]
    [InlineData("x")]
    public void A_user_band_takes_free_text(string label) =>
        Assert.Empty(GradingSchemeRules.Validate(Pct(bands: [ClassificationBand.User(70, label)])));

    [Fact]
    public void A_user_band_may_be_40_characters_but_not_41()
    {
        Assert.Empty(GradingSchemeRules.Validate(Pct(bands: [ClassificationBand.User(70, new string('a', 40))])));
        AssertSingle(Pct(bands: [ClassificationBand.User(70, new string('a', 41))]), GradingSchemeErrorCode.BandLabelInvalid, "bands[0].label");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" padded")]
    [InlineData("padded ")]
    [InlineData("line\nbreak")]
    [InlineData("tab\there")]
    public void A_user_band_name_must_be_trimmed_non_empty_and_free_of_control_characters(string label) =>
        AssertSingle(Pct(bands: [ClassificationBand.User(70, label)]), GradingSchemeErrorCode.BandLabelInvalid, "bands[0].label");

    [Fact]
    public void A_user_band_carries_no_key() =>
        AssertSingle(Pct(bands: [new ClassificationBand(70, "first", "Eins")]), GradingSchemeErrorCode.BandLabelInvalid, "bands[0].label");

    [Fact]
    public void User_band_names_must_be_unique_ignoring_case() =>
        AssertSingle(Pct(bands: [ClassificationBand.User(70, "Gut"), ClassificationBand.User(60, "GUT")]),
            GradingSchemeErrorCode.BandLabelDuplicate, "bands[1].label");

    [Fact]
    public void Preset_and_user_bands_can_be_mixed()
    {
        var band = ClassificationBand.User(60, "2:1");
        Assert.Empty(GradingSchemeRules.Validate(Pct(bands: [new ClassificationBand(70, "uk.first"), band])));
        Assert.Equal("2:1", band.DisplayName(_ => "translated"));
        Assert.Equal("translated", new ClassificationBand(70, "uk.first").DisplayName(_ => "translated"));
        Assert.Equal("uk.first", new ClassificationBand(70, "uk.first").DisplayName());
    }

    [Fact]
    public void Several_problems_are_all_reported()
    {
        var scheme = Valid with { PassMark = 9m, Rounding = GradeRounding.HalfUp(7) };
        var errors = GradingSchemeRules.Validate(scheme);
        Assert.Equal(2, errors.Count);
    }
}
