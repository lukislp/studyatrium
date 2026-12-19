// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Client.Models;
using StudyLife.Shared;
using StudyLife.Shared.Grading;

namespace StudyLife.Client.Tests;

/// <summary>A course's own grading and what the PUT gets of it: "absent = unchanged", an explicit
/// clearGradingOverride only when the course had an override and the user took (part of) it away.</summary>
public class CourseGradingFormTests
{
    private static readonly CourseScaleOverride Percent = new(GradeScale.Percentage, 40m);

    private static UpdateStudyProgramCourseDto Apply(CourseGradingForm form)
    {
        var dto = new UpdateStudyProgramCourseDto();
        form.ApplyTo(dto);
        return dto;
    }

    [Fact]
    public void ACourseLikeTheProgramme_SendsNothing()
    {
        var dto = Apply(CourseGradingForm.From(null, null));

        Assert.Null(dto.ScaleOverride);
        Assert.Null(dto.PassRuleOverride);
        Assert.False(dto.ClearGradingOverride);
    }

    [Fact]
    public void AnUnchangedOverride_IsNotSentAgain()
    {
        var dto = Apply(CourseGradingForm.From(Percent, PassRule.EveryAssessment));

        Assert.Null(dto.ScaleOverride);
        Assert.Null(dto.PassRuleOverride);
        Assert.False(dto.ClearGradingOverride);
    }

    [Fact]
    public void ANewOwnScale_IsSent_WithoutClear()
    {
        var form = CourseGradingForm.From(null, null);
        form.ChooseScale(GradeScaleKind.Percentage);

        var dto = Apply(form);

        Assert.Equal(new CourseScaleOverride(GradeScale.Percentage, 50m), dto.ScaleOverride);
        Assert.Null(dto.PassRuleOverride);
        Assert.False(dto.ClearGradingOverride);
    }

    [Fact]
    public void ChangingOnlyThePassMark_SendsTheScale_NotThePassRule()
    {
        var form = CourseGradingForm.From(Percent, PassRule.EveryAssessment);
        form.Scale!.PassMark = 45m;

        var dto = Apply(form);

        Assert.Equal(new CourseScaleOverride(GradeScale.Percentage, 45m), dto.ScaleOverride);
        Assert.Null(dto.PassRuleOverride);
        Assert.False(dto.ClearGradingOverride);
    }

    [Fact]
    public void BackToLikeTheProgramme_ClearsOnlyBecauseTheCourseHadAnOverride()
    {
        var form = CourseGradingForm.From(Percent, PassRule.EveryAssessment);
        form.ChooseScale(null);
        form.PassRule = null;

        var dto = Apply(form);

        Assert.True(dto.ClearGradingOverride);
        Assert.Null(dto.ScaleOverride);
        Assert.Null(dto.PassRuleOverride);
    }

    [Fact]
    public void TakingOnePartAway_ClearsAndSendsTheOtherAgain()
    {
        // clearGradingOverride drops both parts first, so the part that stays has to be sent along with it.
        var form = CourseGradingForm.From(Percent, PassRule.EveryAssessment);
        form.ChooseScale(null);

        var dto = Apply(form);

        Assert.True(dto.ClearGradingOverride);
        Assert.Null(dto.ScaleOverride);
        Assert.Equal(PassRule.EveryAssessment, dto.PassRuleOverride);
    }

    [Fact]
    public void ChoosingLikeTheProgrammeForACourseWithoutAnOverride_ClearsNothing()
    {
        var form = CourseGradingForm.From(null, null);
        form.ChooseScale(GradeScaleKind.Points);
        form.ChooseScale(null);

        Assert.False(Apply(form).ClearGradingOverride);
        Assert.False(form.IsOverridden);
    }

    [Fact]
    public void AnOverrideThatBreaksTheRules_IsReportedWithTheOverrideFields()
    {
        var form = CourseGradingForm.From(null, null);
        form.ChooseScale(GradeScaleKind.Points);
        form.Scale!.Max = form.Scale.Min;

        var errors = form.Validate();

        Assert.Contains(errors, e => e is { Code: GradingSchemeErrorCode.ScaleRangeInvalid, Field: "scaleOverride.scale.max" });
    }

    [Fact]
    public void TheDraft_SendsTheOverrideOfEachCourse_OnTheMatchingCourse()
    {
        var structure = new StudyProgramStructureDto
        {
            Id = 7,
            Name = "Mine",
            Version = 1,
            Courses =
            [
                new() { Id = 100001, Semester = 1, Name = "A", Ects = 5, ScaleOverride = Percent },
                new() { Id = 100002, Semester = 1, Name = "B", Ects = 5 },
            ],
        };
        var draft = StudyProgramDraft.FromStructure(structure);
        draft.Courses[0].Grading.ChooseScale(null);
        draft.Courses[1].Grading.PassRule = PassRule.EveryAssessment;

        var request = draft.ToUpdateRequest();

        Assert.True(request.Courses[0].ClearGradingOverride);
        Assert.False(request.Courses[1].ClearGradingOverride);
        Assert.Null(request.Courses[0].PassRuleOverride);
        Assert.Equal(PassRule.EveryAssessment, request.Courses[1].PassRuleOverride);
    }
}
