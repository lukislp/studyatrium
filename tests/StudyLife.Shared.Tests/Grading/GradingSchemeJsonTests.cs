// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Text.Json;
using StudyLife.Shared.Grading;

namespace StudyLife.Shared.Tests.Grading;

/// <summary>
/// The scheme is persisted as JSON (and sent through the API), so every enum-like value has a
/// fixed string id. These tests pin the ids: changing one breaks stored data.
/// </summary>
public class GradingSchemeJsonTests
{
    private static readonly GradingScheme Full = new(
        GradeScale.Points(0, 15, true),
        5m,
        GradeRounding.Truncate(1),
        PassRule.EveryAssessment,
        GradeAggregation.CreditWeightedBy(new SemesterWeight(1, 2, 1m), new SemesterWeight(3, 4, 2.5m)),
        [new ClassificationBand(13, "distinction"), new ClassificationBand(10, "merit")]);

    private static void AssertSame(GradingScheme expected, GradingScheme actual)
    {
        Assert.Equal(expected.Scale, actual.Scale);
        Assert.Equal(expected.PassMark, actual.PassMark);
        Assert.Equal(expected.Rounding, actual.Rounding);
        Assert.Equal(expected.PassRule, actual.PassRule);
        Assert.Equal(expected.Aggregation.Kind, actual.Aggregation.Kind);
        Assert.Equal(expected.Aggregation.PeriodWeights, actual.Aggregation.PeriodWeights);
        Assert.Equal(expected.Bands, actual.Bands);
    }

    [Fact]
    public void Generated_context_round_trips_a_full_scheme()
    {
        var json = JsonSerializer.Serialize(Full, StudyLifeJsonContext.Default.GradingScheme);
        var back = JsonSerializer.Deserialize(json, StudyLifeJsonContext.Default.GradingScheme);
        Assert.NotNull(back);
        AssertSame(Full, back!);
        Assert.Empty(GradingSchemeRules.Validate(back!));
    }

    [Fact]
    public void A_user_band_round_trips_and_an_old_key_band_still_reads()
    {
        var scheme = Full with { Bands = [new ClassificationBand(13, "distinction"), ClassificationBand.User(10, "2:1 äö")] };
        var json = JsonSerializer.Serialize(scheme, StudyLifeJsonContext.Default.GradingScheme);

        AssertSame(scheme, JsonSerializer.Deserialize(json, StudyLifeJsonContext.Default.GradingScheme)!);
        Assert.Contains("\"label\":\"2:1 ", json);

        var old = JsonSerializer.Deserialize<ClassificationBand>("{\"threshold\":13,\"labelKey\":\"distinction\"}", new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Equal(new ClassificationBand(13, "distinction"), old);
        Assert.False(old!.IsUserBand);
    }

    [Fact]
    public void Reflection_serializer_agrees_with_the_generated_one()
    {
        var generated = JsonSerializer.Serialize(Full, StudyLifeJsonContext.Default.GradingScheme);
        var reflection = JsonSerializer.Serialize(Full, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Equal(reflection, generated);
    }

    [Fact]
    public void Every_preset_round_trips()
    {
        foreach (var preset in GradingPresets.All)
        {
            var json = JsonSerializer.Serialize(preset.Scheme, StudyLifeJsonContext.Default.GradingScheme);
            var back = JsonSerializer.Deserialize(json, StudyLifeJsonContext.Default.GradingScheme);
            AssertSame(preset.Scheme, back!);
        }
    }

    [Fact]
    public void Germany_has_the_pinned_wire_format()
    {
        var json = JsonSerializer.Serialize(GradingPresets.Germany, StudyLifeJsonContext.Default.GradingScheme);
        Assert.Equal(
            "{\"scale\":{\"kind\":\"german_grade\",\"min\":1.0,\"max\":5.0,\"higherIsBetter\":false},"
            + "\"passMark\":4.0,\"rounding\":{\"mode\":\"none\",\"decimals\":0},\"passRule\":\"average_only\","
            + "\"aggregation\":{\"kind\":\"credit_weighted\",\"periodWeights\":[]},\"bands\":[]}",
            json);
    }

    [Theory]
    [InlineData(GradeScaleKind.GermanGrade, "german_grade")]
    [InlineData(GradeScaleKind.Percentage, "percentage")]
    [InlineData(GradeScaleKind.Points, "points")]
    [InlineData(GradeScaleKind.PassFail, "pass_fail")]
    public void Scale_kind_ids_are_stable(GradeScaleKind kind, string id)
    {
        var json = JsonSerializer.Serialize(kind);
        Assert.Equal($"\"{id}\"", json);
        Assert.Equal(kind, JsonSerializer.Deserialize<GradeScaleKind>(json));
    }

    [Theory]
    [InlineData(RoundingMode.None, "none")]
    [InlineData(RoundingMode.HalfUp, "half_up")]
    [InlineData(RoundingMode.Truncate, "truncate")]
    public void Rounding_mode_ids_are_stable(RoundingMode mode, string id)
    {
        var json = JsonSerializer.Serialize(mode);
        Assert.Equal($"\"{id}\"", json);
        Assert.Equal(mode, JsonSerializer.Deserialize<RoundingMode>(json));
    }

    [Theory]
    [InlineData(PassRule.AverageOnly, "average_only")]
    [InlineData(PassRule.EveryAssessment, "every_assessment")]
    public void Pass_rule_ids_are_stable(PassRule rule, string id)
    {
        var json = JsonSerializer.Serialize(rule);
        Assert.Equal($"\"{id}\"", json);
        Assert.Equal(rule, JsonSerializer.Deserialize<PassRule>(json));
    }

    [Fact]
    public void Aggregation_kind_id_is_stable() =>
        Assert.Equal("\"credit_weighted\"", JsonSerializer.Serialize(AggregationKind.CreditWeighted));

    [Fact]
    public void Unknown_id_is_rejected_not_mapped_to_a_default() =>
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<GradeScaleKind>("\"metric_ton\""));
}
