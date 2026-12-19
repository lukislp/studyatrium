// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Server.Services;
using StudyLife.Shared.Grading;

namespace StudyLife.Server.Tests;

/// <summary>The stored form of grading schemes and course overrides (no host needed).</summary>
public class GradingSchemeStoreTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not json")]
    [InlineData("{\"scale\":{\"kind\":\"letter_grade\"}}")]
    // Reads as a scheme but breaks the rules (pass mark outside the scale): never trusted.
    [InlineData("{\"scale\":{\"kind\":\"german_grade\",\"min\":1,\"max\":5,\"higherIsBetter\":false},\"passMark\":9,\"rounding\":{\"mode\":\"none\",\"decimals\":0},\"passRule\":\"average_only\",\"aggregation\":{\"kind\":\"credit_weighted\",\"periodWeights\":[]},\"bands\":[]}")]
    public void ReadScheme_FallsBackToGermany_ForNothingOrAnythingUnreadable(string? json) =>
        Assert.Equal(GradingPresets.Germany.PassMark, GradingSchemeStore.ReadScheme(json).PassMark);

    [Fact]
    public void ASchemeRoundTrips_WithItsPeriodWeightsAndBands()
    {
        var scheme = new GradingScheme(GradeScale.Percentage, 40m, GradeRounding.Truncate(1), PassRule.EveryAssessment,
            GradeAggregation.CreditWeightedBy(new SemesterWeight(1, 2, 0m), new SemesterWeight(3, 4, 2.5m)),
            new[] { new ClassificationBand(70m, "first") });

        var read = GradingSchemeStore.ReadScheme(GradingSchemeStore.Serialize(scheme));

        Assert.Equal(GradingSchemeStore.Serialize(scheme), GradingSchemeStore.Serialize(read));
        Assert.Equal(PassRule.EveryAssessment, read.PassRule);
        Assert.Equal(GradeScale.Percentage, read.Scale);
        Assert.Equal(new SemesterWeight(3, 4, 2.5m), read.Aggregation.PeriodWeights[1]);
        Assert.Equal("first", Assert.Single(read.Bands).LabelKey);
    }

    [Fact]
    public void AFreeTextBand_RoundTripsThroughTheStore_AndOldKeyBandsStillRead()
    {
        var scheme = GradingPresets.Germany with { Bands = new[] { new ClassificationBand(1.5m, "distinction"), ClassificationBand.User(2.5m, "Gut, 2:1 ü") } };

        var json = GradingSchemeStore.Serialize(scheme);
        var read = GradingSchemeStore.ReadScheme(json);

        Assert.Equal(json, GradingSchemeStore.Serialize(read));
        Assert.Equal("Gut, 2:1 ü", read.Bands[1].Label);
        Assert.Null(read.Bands[0].Label);

        // Stored before user bands existed: a band has only a threshold and a key.
        var oldJson = "{\"scale\":{\"kind\":\"german_grade\",\"min\":1,\"max\":5,\"higherIsBetter\":false},\"passMark\":4,\"rounding\":{\"mode\":\"none\",\"decimals\":0},\"passRule\":\"average_only\",\"aggregation\":{\"kind\":\"credit_weighted\",\"periodWeights\":[]},\"bands\":[{\"threshold\":1.5,\"labelKey\":\"distinction\"}]}";
        var old = GradingSchemeStore.ReadScheme(oldJson);
        Assert.Equal(new ClassificationBand(1.5m, "distinction"), Assert.Single(old.Bands));
    }

    [Fact]
    public void AnEmptyOverride_IsNeverStored()
    {
        Assert.Null(GradingSchemeStore.Serialize(null, null));
        Assert.Null(GradingSchemeStore.ReadOverride(null));
        Assert.Null(GradingSchemeStore.ReadOverride("{}"));
        Assert.Null(GradingSchemeStore.ReadOverride("garbage"));
    }

    [Fact]
    public void AnOverrideRoundTrips_AndAnInvalidStoredOneIsIgnored()
    {
        var json = GradingSchemeStore.Serialize(new CourseScaleOverride(GradeScale.Percentage, 40m), PassRule.EveryAssessment);
        var read = GradingSchemeStore.ReadOverride(json)!;
        Assert.Equal(40m, read.Scale!.PassMark);
        Assert.Equal(PassRule.EveryAssessment, read.PassRule);

        var broken = GradingSchemeStore.Serialize(new CourseScaleOverride(GradeScale.Percentage, 400m), null);
        Assert.Null(GradingSchemeStore.ReadOverride(broken));
    }

    [Fact]
    public void Effective_putsTheCoursesOverrideOnTheProgrammesScheme()
    {
        var programme = GradingSchemeStore.Serialize(new GradingScheme(GradeScale.Percentage, 50m, GradeRounding.HalfUp(1),
            PassRule.AverageOnly, GradeAggregation.CreditWeighted, Array.Empty<ClassificationBand>()));
        var overrideJson = GradingSchemeStore.Serialize(new CourseScaleOverride(GradeScale.German, 4m), null);

        var scheme = GradingSchemeStore.Effective(programme, overrideJson);

        Assert.Equal(GradeScale.German, scheme.Scale);
        Assert.Equal(4m, scheme.PassMark);
        Assert.Equal(GradeRounding.HalfUp(1), scheme.Rounding); // stays the programme's
        Assert.Equal(GradeScale.German, GradingSchemeStore.Effective(null, null).Scale);
    }

    [Fact]
    public void ErrorCodes_AreKebabCase()
    {
        var error = GradingSchemeStore.ToValidationError(new GradingSchemeError(GradingSchemeErrorCode.PassMarkOutsideScale, "passMark"), "gradingScheme.");
        Assert.Equal(new ValidationError("pass-mark-outside-scale", "gradingScheme.passMark"), error);
        Assert.Equal("score-out-of-scale",
            GradingSchemeStore.ToValidationError(new AssessmentError(AssessmentErrorCode.ScoreOutOfScale, "score")).Code);
    }
}
