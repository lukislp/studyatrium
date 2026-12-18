// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Shared.Grading;

namespace StudyLife.Shared.Tests.Grading;

public class AssessmentRulesTests
{
    [Fact]
    public void ValidGroup_hasNoErrors() =>
        Assert.Empty(AssessmentRules.ValidateGroup("Quizzes", 20m));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void EmptyName_isRejected(string? name)
    {
        var error = Assert.Single(AssessmentRules.ValidateGroup(name, 1m));
        Assert.Equal(new AssessmentError(AssessmentErrorCode.NameEmpty, "name"), error);
    }

    [Fact]
    public void NameLengthIsMeasuredAfterTrimming()
    {
        var atLimit = "  " + new string('x', AssessmentRules.MaxNameLength) + "  ";
        Assert.Empty(AssessmentRules.ValidateGroup(atLimit, 1m));

        var tooLong = new string('x', AssessmentRules.MaxNameLength + 1);
        var error = Assert.Single(AssessmentRules.ValidateGroup(tooLong, 1m));
        Assert.Equal(AssessmentErrorCode.NameTooLong, error.Code);
    }

    [Fact]
    public void WeightBounds_zeroAndMaxAreAllowed_negativeAndAboveAreNot()
    {
        Assert.Empty(AssessmentRules.ValidateGroup("a", 0m));
        Assert.Empty(AssessmentRules.ValidateGroup("a", AssessmentRules.MaxWeight));
        Assert.Equal(AssessmentErrorCode.WeightNegative, Assert.Single(AssessmentRules.ValidateGroup("a", -0.01m)).Code);
        Assert.Equal(AssessmentErrorCode.WeightTooLarge, Assert.Single(AssessmentRules.ValidateGroup("a", AssessmentRules.MaxWeight + 0.01m)).Code);
    }

    [Fact]
    public void Score_mustBeAValueOfTheScale_orNull()
    {
        Assert.Empty(AssessmentRules.ValidateAssessment("Exam", 1m, null, GradeScale.German));
        Assert.Empty(AssessmentRules.ValidateAssessment("Exam", 1m, 1.3m, GradeScale.German));
        Assert.Empty(AssessmentRules.ValidateAssessment("Exam", 1m, 5.0m, GradeScale.German));

        var tooHigh = Assert.Single(AssessmentRules.ValidateAssessment("Exam", 1m, 85m, GradeScale.German));
        Assert.Equal(new AssessmentError(AssessmentErrorCode.ScoreOutOfScale, "score"), tooHigh);
        Assert.Empty(AssessmentRules.ValidateAssessment("Exam", 1m, 85m, GradeScale.Percentage));
        Assert.Single(AssessmentRules.ValidateAssessment("Exam", 1m, 100.1m, GradeScale.Percentage));
    }

    [Fact]
    public void PassFailScale_acceptsOnlyZeroAndOne()
    {
        Assert.Empty(AssessmentRules.ValidateAssessment("Lab", 1m, 1m, GradeScale.PassFail));
        Assert.Empty(AssessmentRules.ValidateAssessment("Lab", 1m, 0m, GradeScale.PassFail));
        Assert.Single(AssessmentRules.ValidateAssessment("Lab", 1m, 0.5m, GradeScale.PassFail));
    }

    [Fact]
    public void AllProblemsAreReportedTogether()
    {
        var errors = AssessmentRules.ValidateAssessment("", -1m, 9m, GradeScale.German);
        Assert.Equal(
            [AssessmentErrorCode.NameEmpty, AssessmentErrorCode.WeightNegative, AssessmentErrorCode.ScoreOutOfScale],
            errors.Select(e => e.Code).ToArray());
    }

    [Fact]
    public void NormalizeName_trims_and_treatsNullAsEmpty()
    {
        Assert.Equal("Exam", AssessmentRules.NormalizeName("  Exam "));
        Assert.Equal("", AssessmentRules.NormalizeName(null));
    }
}
