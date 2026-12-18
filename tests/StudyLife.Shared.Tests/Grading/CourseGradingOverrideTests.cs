// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Shared.Grading;

namespace StudyLife.Shared.Tests.Grading;

public class CourseGradingOverrideTests
{
    [Fact]
    public void NothingOverridden_isValid_andEmpty()
    {
        Assert.Empty(CourseGradingOverrideRules.Validate(null, null));
        Assert.True(new CourseGradingOverride(null, null).IsEmpty);
        Assert.False(new CourseGradingOverride(null, PassRule.EveryAssessment).IsEmpty);
    }

    [Fact]
    public void ValidScaleOverride_passes()
    {
        Assert.Empty(CourseGradingOverrideRules.Validate(new CourseScaleOverride(GradeScale.Percentage, 40m), PassRule.EveryAssessment));
        Assert.Empty(CourseGradingOverrideRules.Validate(new CourseScaleOverride(GradeScale.Points(0, 15, true), 5m), null));
    }

    [Fact]
    public void PassMarkOutsideTheOverrideScale_isReportedOnTheOverrideField()
    {
        var error = Assert.Single(CourseGradingOverrideRules.Validate(new CourseScaleOverride(GradeScale.Percentage, 140m), null));
        Assert.Equal(new GradingSchemeError(GradingSchemeErrorCode.PassMarkOutsideScale, "scaleOverride.passMark"), error);
    }

    [Fact]
    public void ScaleThatIsNotCanonical_isReported()
    {
        var odd = new GradeScale(GradeScaleKind.Percentage, 0m, 50m, true);
        var error = Assert.Single(CourseGradingOverrideRules.Validate(new CourseScaleOverride(odd, 20m), null));
        Assert.Equal(GradingSchemeErrorCode.ScaleNotCanonical, error.Code);
        Assert.Equal("scaleOverride.scale", error.Field);
    }

    [Fact]
    public void MissingScale_andUndefinedPassRule_areReported()
    {
        var missing = Assert.Single(CourseGradingOverrideRules.Validate(new CourseScaleOverride(null!, 4m), null));
        Assert.Equal(new GradingSchemeError(GradingSchemeErrorCode.MissingValue, "scaleOverride.scale"), missing);

        var unknown = Assert.Single(CourseGradingOverrideRules.Validate(null, (PassRule)99));
        Assert.Equal(new GradingSchemeError(GradingSchemeErrorCode.UnknownValue, "passRuleOverride"), unknown);
    }

    [Fact]
    public void ApplyTo_putsTheOverrideOnTopOfTheProgrammeScheme()
    {
        var programme = GradingPresets.Germany;

        var scaled = new CourseGradingOverride(new CourseScaleOverride(GradeScale.Percentage, 40m), null).ApplyTo(programme);
        Assert.Equal(GradeScale.Percentage, scaled.Scale);
        Assert.Equal(40m, scaled.PassMark);
        Assert.Equal(programme.PassRule, scaled.PassRule);
        Assert.Equal(programme.Rounding, scaled.Rounding);

        var ruled = new CourseGradingOverride(null, PassRule.EveryAssessment).ApplyTo(programme);
        Assert.Equal(programme.Scale, ruled.Scale);
        Assert.Equal(PassRule.EveryAssessment, ruled.PassRule);
    }
}
