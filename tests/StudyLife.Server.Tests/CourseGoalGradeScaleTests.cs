// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using StudyLife.Server.Services;
using StudyLife.Shared;
using StudyLife.Shared.Grading;

namespace StudyLife.Server.Tests;

/// <summary>
/// The final grade of a course goal is a value of the course's own grading scale (its programme's
/// scheme with the course's override), not always a German grade: found in the v5.16.2 device test,
/// where a UK programme (0-100) could not store a final grade at all.
/// </summary>
public class CourseGoalGradeScaleTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory;
    private readonly HttpClient _client;

    public CourseGoalGradeScaleTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    private Task<ServiceResult<CourseGoalDto>> SaveAsync(int courseId, decimal? grade) =>
        _factory.WithServiceAsync<ICourseGoalService, ServiceResult<CourseGoalDto>>(
            (goals, _) => goals.SaveAsync(courseId, new CourseGoalDto { CourseName = "ignored", Grade = grade, CompletedAt = DateTime.UtcNow }));

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.7)]
    [InlineData(5.0)]
    public async Task German_programme_accepts_a_german_grade(double grade)
    {
        var courseId = await CreateCourseAsync(null);

        var result = await SaveAsync(courseId, (decimal)grade);

        Assert.Equal(ServiceOutcome.Success, result.Outcome);
        Assert.Equal((decimal)grade, result.Value!.Grade);
    }

    [Theory]
    [InlineData(0.9)]
    [InlineData(5.1)]
    [InlineData(64)]
    public async Task German_programme_rejects_a_value_outside_1_to_5(double grade)
    {
        var courseId = await CreateCourseAsync(null);

        var result = await SaveAsync(courseId, (decimal)grade);

        Assert.Equal(ServiceOutcome.Invalid, result.Outcome);
        Assert.Equal("Grade must be between 1.0 and 5.0.", result.Error);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(64)]
    [InlineData(100)]
    public async Task Uk_programme_accepts_a_percentage(double grade)
    {
        var courseId = await CreateCourseAsync(GradingPresets.UnitedKingdom);

        var result = await SaveAsync(courseId, (decimal)grade);

        Assert.Equal(ServiceOutcome.Success, result.Outcome);
        Assert.Equal((decimal)grade, result.Value!.Grade);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(101)]
    public async Task Uk_programme_rejects_a_value_outside_0_to_100_and_names_the_range(double grade)
    {
        var courseId = await CreateCourseAsync(GradingPresets.UnitedKingdom);

        var result = await SaveAsync(courseId, (decimal)grade);

        Assert.Equal(ServiceOutcome.Invalid, result.Outcome);
        Assert.Equal("Grade must be between 0 and 100.", result.Error);
    }

    [Fact]
    public async Task Swiss_programme_accepts_1_to_6_and_rejects_beyond()
    {
        var courseId = await CreateCourseAsync(GradingPresets.Switzerland);

        Assert.Equal(ServiceOutcome.Success, (await SaveAsync(courseId, 5.5m)).Outcome);
        Assert.Equal(ServiceOutcome.Success, (await SaveAsync(courseId, 6m)).Outcome);
        var rejected = await SaveAsync(courseId, 6.5m);
        Assert.Equal(ServiceOutcome.Invalid, rejected.Outcome);
        Assert.Equal("Grade must be between 1 and 6.", rejected.Error);
    }

    [Fact]
    public async Task A_course_with_its_own_scale_validates_against_that_scale()
    {
        // A German-graded module inside a UK programme: its final grade is a German grade.
        var courseId = await CreateCourseAsync(GradingPresets.UnitedKingdom);
        await _factory.WithDbAsync(async db =>
        {
            var row = await db.CustomCourses.FirstAsync(c => StudyProgramCatalog.CustomCourseIdOffset + c.Id == courseId);
            row.GradingOverrideJson = GradingSchemeStore.Serialize(new CourseScaleOverride(GradeScale.German, 4.0m), null);
            await db.SaveChangesAsync();
        });

        Assert.Equal(ServiceOutcome.Success, (await SaveAsync(courseId, 1.3m)).Outcome);
        Assert.Equal(ServiceOutcome.Invalid, (await SaveAsync(courseId, 64m)).Outcome);
    }

    [Fact]
    public async Task No_grade_is_always_accepted()
    {
        var courseId = await CreateCourseAsync(GradingPresets.UnitedKingdom);

        Assert.Equal(ServiceOutcome.Success, (await SaveAsync(courseId, null)).Outcome);
    }

    [Fact]
    public async Task The_endpoint_answers_400_with_the_range_of_the_scheme()
    {
        var courseId = await CreateCourseAsync(GradingPresets.UnitedKingdom);

        var ok = await _client.PutAsJsonAsync($"/api/coursegoals/{courseId}", new CourseGoalDto { CourseId = courseId, CourseName = "x", Grade = 64m });
        var rejected = await _client.PutAsJsonAsync($"/api/coursegoals/{courseId}", new CourseGoalDto { CourseId = courseId, CourseName = "x", Grade = 101m });

        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Contains("between 0 and 100", await rejected.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task An_archived_course_keeps_its_programmes_scale()
    {
        var courseId = await CreateCourseAsync(GradingPresets.UnitedKingdom);
        Assert.Equal(ServiceOutcome.Success, (await SaveAsync(courseId, 64m)).Outcome);
        await _factory.WithDbAsync(async db =>
        {
            var row = await db.CustomCourses.FirstAsync(c => StudyProgramCatalog.CustomCourseIdOffset + c.Id == courseId);
            row.ArchivedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
        });

        Assert.Equal(ServiceOutcome.Success, (await SaveAsync(courseId, 70m)).Outcome);
        var rejected = await SaveAsync(courseId, 1000m);
        Assert.Equal(ServiceOutcome.Invalid, rejected.Outcome);
        Assert.Equal("Grade must be between 0 and 100.", rejected.Error);
    }

    [Fact]
    public async Task A_goal_of_a_deleted_course_keeps_its_grade_or_loses_it_but_gets_no_new_one()
    {
        // The goal outlives its course (deleting a programme leaves goals behind). Its scale is gone,
        // so a grade nothing can check is not accepted - and not checked against Germany either.
        var (programmeId, courseId) = await CreateProgrammeAsync(GradingPresets.UnitedKingdom);
        Assert.Equal(ServiceOutcome.Success, (await SaveAsync(courseId, 64m)).Outcome);
        (await _client.DeleteAsync($"/api/studyprograms/{programmeId}")).EnsureSuccessStatusCode();

        var unchanged = await SaveAsync(courseId, 64m); // e.g. a note or a topic tick: the grade is sent along
        Assert.Equal(ServiceOutcome.Success, unchanged.Outcome);
        Assert.Equal(64m, unchanged.Value!.Grade);

        var changed = await SaveAsync(courseId, 70m);
        Assert.Equal(ServiceOutcome.Invalid, changed.Outcome);
        Assert.Equal(CourseGoalService.GradeOfDeletedCourseMessage, changed.Error);
        var german = await SaveAsync(courseId, 1.3m); // would have passed as a German grade
        Assert.Equal(ServiceOutcome.Invalid, german.Outcome);

        var removed = await SaveAsync(courseId, null);
        Assert.Equal(ServiceOutcome.Success, removed.Outcome);
        Assert.Null(removed.Value!.Grade);
    }

    [Fact]
    public async Task A_new_goal_for_an_unknown_course_is_refused_before_any_grade_is_looked_at()
    {
        var result = await SaveAsync(999_999_999, 1.3m);

        Assert.Equal(ServiceOutcome.Invalid, result.Outcome);
        Assert.Equal(CourseValidationMessages.UnknownCourseId(999_999_999), result.Error);
    }

    [Fact]
    public void The_message_of_a_pass_fail_scale_names_both_values()
    {
        Assert.Equal("Grade must be 0 (not passed) or 1 (passed).", CourseGoalService.GradeOutOfScaleMessage(GradeScale.PassFail));
    }

    /// <summary>A new programme with one course on <paramref name="scheme"/> (null = Germany); returns the public course id.</summary>
    private async Task<int> CreateCourseAsync(GradingScheme? scheme) => (await CreateProgrammeAsync(scheme)).CourseId;

    private async Task<(int ProgrammeId, int CourseId)> CreateProgrammeAsync(GradingScheme? scheme)
    {
        var response = await _client.PostAsJsonAsync("/api/studyprograms", new CreateStudyProgramRequestDto
        {
            Name = $"Goal scale {Guid.NewGuid():N}",
            Courses = new() { new() { Semester = 3, Name = "Module", Ects = 5 } },
            GradingScheme = scheme,
        });
        response.EnsureSuccessStatusCode();
        var summary = (await response.Content.ReadFromJsonAsync<StudyProgramSummaryDto>())!;
        var structure = (await _client.GetFromJsonAsync<StudyProgramStructureDto>($"/api/studyprograms/{summary.Id}/structure"))!;
        return (summary.Id, structure.Courses.Single().Id);
    }
}
