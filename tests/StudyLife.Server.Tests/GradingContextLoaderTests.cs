// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using StudyLife.Server.Data;
using StudyLife.Server.Services;
using StudyLife.Shared;
using StudyLife.Shared.Grading;

namespace StudyLife.Server.Tests;

/// <summary>
/// The grade read model: which scheme, override, groups and assessments reach the calculation.
/// The mapping of rows to calculator inputs is a pure helper; the loading is exercised on a real
/// database with several programmes in one call.
/// </summary>
public class GradingContextLoaderTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory;
    private readonly HttpClient _client;

    public GradingContextLoaderTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    private static AssessmentEntity Row(int id, int? groupId, decimal weight, decimal? score, int sort = 0) =>
        new() { Id = id, GroupId = groupId, Weight = weight, Score = score, SortOrder = sort };

    private static AssessmentGroupEntity Group(int id, decimal weight, int sort = 0) =>
        new() { Id = id, Weight = weight, SortOrder = sort };

    [Fact]
    public void Build_SplitsTopLevelAndGroupedAssessments_InStoredOrder()
    {
        var (top, groups) = GradingContextLoader.Build(
            [Row(1, null, 60m, 2.0m, sort: 1), Row(2, 10, 1m, 1.0m), Row(3, 10, 1m, null, sort: 1), Row(4, null, 10m, null, sort: 0)],
            [Group(10, 30m)]);

        Assert.Equal([new AssessmentInput(10m, null), new AssessmentInput(60m, 2.0m)], top);
        var group = Assert.Single(groups);
        Assert.Equal(30m, group.Weight);
        Assert.Equal([new AssessmentInput(1m, 1.0m), new AssessmentInput(1m, null)], group.Items);
    }

    [Fact]
    public void Build_AnAssessmentWhoseGroupIsGone_CountsAsTopLevel()
    {
        var (top, groups) = GradingContextLoader.Build([Row(1, 99, 50m, 3.0m)], []);

        Assert.Equal([new AssessmentInput(50m, 3.0m)], top);
        Assert.Empty(groups);
    }

    [Fact]
    public async Task Load_ReturnsSchemeOverrideAndAssessmentsPerProgramme()
    {
        var percentage = GradingPresets.Germany with { Scale = GradeScale.Percentage, PassMark = 40m };
        var plain = await CreateProgrammeAsync(null);
        var scheme = await CreateProgrammeAsync(percentage);
        var overridden = scheme.Courses[0];
        await _factory.WithDbAsync(async db =>
        {
            var row = await db.CustomCourses.FirstAsync(c => StudyProgramCatalog.CustomCourseIdOffset + c.Id == overridden);
            row.GradingOverrideJson = GradingSchemeStore.Serialize(new CourseScaleOverride(GradeScale.German, 4.0m), PassRule.EveryAssessment);
            db.Assessments.Add(new AssessmentEntity { CourseId = overridden, Name = "Exam", Weight = 100m, Score = 2.0m });
            // An assessment of a course in ANOTHER programme must not leak into this one.
            db.Assessments.Add(new AssessmentEntity { CourseId = plain.Courses[0], Name = "Other", Weight = 1m, Score = 1.0m });
            await db.SaveChangesAsync();
        });

        var both = await _factory.WithDbAsync(async db =>
            await new GradingContextLoader(db).LoadAsync(new[] { plain.ProgramId, scheme.ProgramId }));

        Assert.Equal(GradeScaleKind.GermanGrade, both[plain.ProgramId].Scheme.Scale.Kind);
        Assert.Equal(GradeScaleKind.Percentage, both[scheme.ProgramId].Scheme.Scale.Kind);
        var data = Assert.Single(both[scheme.ProgramId].Courses).Value;
        Assert.Equal(scheme.Courses[0], Assert.Single(both[scheme.ProgramId].Courses).Key);
        Assert.Equal(PassRule.EveryAssessment, data.PassRuleOverride);
        Assert.Equal(new CourseScaleOverride(GradeScale.German, 4.0m), data.ScaleOverride);
        Assert.Equal([new AssessmentInput(100m, 2.0m)], data.Assessments);
        Assert.Equal(plain.Courses[0], Assert.Single(both[plain.ProgramId].Courses).Key);
    }

    [Fact]
    public async Task Load_NoProgramme_IsGermanyWithoutAssessments()
    {
        var context = await _factory.WithDbAsync(async db => await new GradingContextLoader(db).LoadAsync((int?)null));

        Assert.Same(GradingContext.Germany, context);
    }

    [Fact]
    public async Task Load_AProgrammeWithoutStoredScheme_IsGermany()
    {
        var created = await CreateProgrammeAsync(null);

        var context = await _factory.WithDbAsync(async db => await new GradingContextLoader(db).LoadAsync(created.ProgramId));

        Assert.Equal(GradingPresets.Germany, context.Scheme);
        Assert.Empty(context.Courses);
    }

    private sealed record Created(int ProgramId, List<int> Courses);

    private async Task<Created> CreateProgrammeAsync(GradingScheme? scheme)
    {
        var response = await _client.PostAsJsonAsync("/api/studyprograms", new CreateStudyProgramRequestDto
        {
            Name = $"Loader {Guid.NewGuid():N}",
            Courses = new() { new() { Semester = 1, Name = "A", Ects = 5 }, new() { Semester = 1, Name = "B", Ects = 5 } },
            GradingScheme = scheme,
        });
        response.EnsureSuccessStatusCode();
        var summary = (await response.Content.ReadFromJsonAsync<StudyProgramSummaryDto>())!;
        var structure = (await _client.GetFromJsonAsync<StudyProgramStructureDto>($"/api/studyprograms/{summary.Id}/structure"))!;
        return new Created(summary.Id, structure.Courses.Select(c => c.Id).ToList());
    }
}
