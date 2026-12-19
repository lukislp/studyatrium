// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Net;
using System.Net.Http.Json;
using StudyLife.Server.Data;
using StudyLife.Server.Services;
using StudyLife.Shared;
using StudyLife.Shared.Grading;

namespace StudyLife.Server.Tests;

/// <summary>
/// GET /api/studyprograms/{id}/grading-context: the facts the client calculates with when it has no server
/// summary (offline, an older server) - the programme's scheme and its courses' assessments - read-only,
/// session-only and scoped to the signed-in user. The parity test is the point of the endpoint: the
/// client's route (this context plus the assessments the editor loads, through the shared mapper and the
/// shared calculator) gives the same numbers the server reports for a custom scheme with assessments.
/// </summary>
public class GradingContextEndpointTests : IClassFixture<CustomWebApplicationFactory>
{
    private static int _dayCount;
    private readonly CustomWebApplicationFactory _factory;
    private readonly HttpClient _client;

    public GradingContextEndpointTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    private static readonly GradingScheme Percent = new(
        GradeScale.Percentage, 40m, GradeRounding.HalfUp(1), PassRule.AverageOnly, GradeAggregation.CreditWeighted,
        new[] { new ClassificationBand(70m, "uk.first"), ClassificationBand.User(40m, "Pass") });

    private async Task<(int ProgramId, List<int> Courses)> CreateProgrammeAsync(GradingScheme? scheme, HttpClient? client = null)
    {
        client ??= _client;
        var response = await client.PostAsJsonAsync("/api/studyprograms", new CreateStudyProgramRequestDto
        {
            Name = $"Context {Guid.NewGuid():N}",
            GradingScheme = scheme,
            Courses = new() { new() { Semester = 1, Name = "A", Ects = 5 }, new() { Semester = 1, Name = "B", Ects = 10 }, new() { Semester = 1, Name = "C", Ects = 5 } },
        });
        response.EnsureSuccessStatusCode();
        var summary = (await response.Content.ReadFromJsonAsync<StudyProgramSummaryDto>())!;
        var structure = (await client.GetFromJsonAsync<StudyProgramStructureDto>($"/api/studyprograms/{summary.Id}/structure"))!;
        return (summary.Id, structure.Courses.Select(c => c.Id).ToList());
    }

    private async Task<int> GroupAsync(int courseId, string name, decimal weight)
    {
        var response = await _client.PostAsJsonAsync($"/api/courses/{courseId}/assessment-groups", new AssessmentGroupRequestDto { Name = name, Weight = weight });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<AssessmentGroupDto>())!.Id;
    }

    private async Task AssessmentAsync(int courseId, string name, decimal weight, decimal? score, int? groupId = null)
    {
        var response = await _client.PostAsJsonAsync($"/api/courses/{courseId}/assessments",
            new AssessmentRequestDto { Name = name, Weight = weight, Score = score, GroupId = groupId });
        response.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task TheContext_CarriesTheSchemeAndTheAssessmentsOfEveryCourse()
    {
        var (programId, courses) = await CreateProgrammeAsync(Percent);
        var quizzes = await GroupAsync(courses[0], "Quizzes", 40m);
        await AssessmentAsync(courses[0], "Quiz 1", 1m, 80m, quizzes);
        await AssessmentAsync(courses[0], "Quiz 2", 1m, null, quizzes);
        await AssessmentAsync(courses[0], "Exam", 60m, 55m);

        var context = (await _client.GetFromJsonAsync<GradingContext>($"/api/studyprograms/{programId}/grading-context"))!;

        Assert.Equal(GradeScaleKind.Percentage, context.Scheme.Scale.Kind);
        Assert.Equal(40m, context.Scheme.PassMark);
        Assert.Equal(2, context.Scheme.Bands.Count);
        var data = context.Courses[courses[0]];
        Assert.Equal(new[] { 60m }, data.Assessments.Select(a => a.Weight));
        var group = Assert.Single(data.Groups);
        Assert.Equal(40m, group.Weight);
        Assert.Equal(new decimal?[] { 80m, null }, group.Items.Select(i => i.Grade));
    }

    [Fact]
    public async Task AProgrammeWithoutACustomScheme_IsTheGermanyPreset()
    {
        var (programId, _) = await CreateProgrammeAsync(null);

        var context = (await _client.GetFromJsonAsync<GradingContext>($"/api/studyprograms/{programId}/grading-context"))!;

        Assert.Equal(GradeScaleKind.GermanGrade, context.Scheme.Scale.Kind);
        Assert.Equal(4.0m, context.Scheme.PassMark);
    }

    [Fact]
    public async Task AnUnknownProgramme_IsNotFound()
    {
        var response = await _client.GetAsync("/api/studyprograms/987654/grading-context");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task AnotherUsersProgramme_IsNotFound()
    {
        var (programId, courses) = await CreateProgrammeAsync(Percent);
        await AssessmentAsync(courses[0], "Exam", 1m, 70m);
        var token = await _factory.WithDbAsync(async db =>
        {
            var user = new AuthUserEntity { DisplayName = "Other", CreatedAt = DateTime.UtcNow };
            db.AuthUsers.Add(user);
            await db.SaveChangesAsync();
            var issued = AuthSessionService.IssueSession(db, user.Id, DateTime.UtcNow);
            await db.SaveChangesAsync();
            return issued;
        });
        using var other = ApiKeyTestHelpers.CreateClientWithKey(_factory, null);
        other.DefaultRequestHeaders.Add(AuthSessionService.TokenHeaderName, token);

        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/studyprograms/{programId}/grading-context")).StatusCode);
    }

    [Fact]
    public async Task AnApiKeyWithoutTheAssessmentsScope_IsForbidden_AndAnonymousIsUnauthorized()
    {
        var (programId, _) = await CreateProgrammeAsync(null);
        var generated = await _client.PostAsync("/api/settings/ha-api-key/generate", null);
        var key = (await generated.Content.ReadFromJsonAsync<System.Text.Json.JsonDocument>())!.RootElement.GetProperty("apiKey").GetString()!;
        using var keyClient = ApiKeyTestHelpers.CreateClientWithKey(_factory, key);
        using var anonymous = ApiKeyTestHelpers.CreateClientWithKey(_factory, null);

        // The scope Assessments.GetAll opens it (AssessmentsReadScopeTests); the ha slot does not have it.
        Assert.Equal(HttpStatusCode.Forbidden, (await keyClient.GetAsync($"/api/studyprograms/{programId}/grading-context")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/studyprograms/{programId}/grading-context")).StatusCode);

        await _client.PostAsync("/api/settings/ha-api-key/revoke", null);
    }

    /// <summary>
    /// The client's route for a custom scheme with assessments, group included: load the context and each
    /// course's assessments over the API, map them with the shared mapper, calculate with the shared
    /// calculator - and compare with the numbers the server reports for the same programme.
    /// </summary>
    [Fact]
    public async Task TheClientRoute_GivesTheServersNumbers_ForACustomSchemeWithAssessments()
    {
        var (programId, courses) = await CreateProgrammeAsync(Percent);
        // A: a group of two quizzes (one open) and an exam -> provisional. B: complete. C: no assessments.
        var quizzes = await GroupAsync(courses[0], "Quizzes", 40m);
        await AssessmentAsync(courses[0], "Quiz 1", 1m, 80m, quizzes);
        await AssessmentAsync(courses[0], "Quiz 2", 1m, null, quizzes);
        await AssessmentAsync(courses[0], "Exam", 60m, 55m);
        await AssessmentAsync(courses[1], "Project", 30m, 72m);
        await AssessmentAsync(courses[1], "Exam", 70m, 64m);

        var day = DateTime.Today.AddDays(-1 - Interlocked.Increment(ref _dayCount) - 200);
        for (var i = 0; i < courses.Count; i++)
        {
            var session = await _client.PostAsJsonAsync("/api/sessions", new StudySessionDto
            {
                CourseId = courses[i],
                CourseName = "x",
                CourseColor = "#000000",
                StartTime = day.AddHours(9 + 2 * i),
                EndTime = day.AddHours(10 + 2 * i),
                IsCompleted = true,
            });
            Assert.True(session.IsSuccessStatusCode, await session.Content.ReadAsStringAsync());
        }
        await BackgroundTaskTestSettings.PutAsync(_client, settings =>
        {
            settings.ActiveStudyProgramId = programId;
            settings.SelectedCourseIds = courses;
        });

        // What the server reports.
        var server = (await _client.GetFromJsonAsync<MetricsSummaryDto>($"/api/metrics/summary?program={programId}"))!;

        // What the client works out from the same two routes.
        var context = (await _client.GetFromJsonAsync<GradingContext>($"/api/studyprograms/{programId}/grading-context"))!;
        var client = new Dictionary<int, CourseGradeResult>();
        foreach (var courseId in courses)
        {
            var rows = (await _client.GetFromJsonAsync<CourseAssessmentsDto>($"/api/courses/{courseId}/assessments"))!;
            var input = AssessmentInputs.ForCourse(courseId, context.Courses.GetValueOrDefault(courseId), rows, finalGrade: null);
            client[courseId] = CourseGradeCalculator.Calculate(input, context.Scheme);
        }

        Assert.Equal(2, server.CourseGrades.Count);
        foreach (var serverGrade in server.CourseGrades)
        {
            var mine = client[serverGrade.CourseId];
            Assert.Equal(serverGrade.EffectiveGrade, mine.Grade);
            Assert.Equal(serverGrade.IsProvisional, mine.IsProvisional);
            Assert.Equal(serverGrade.GradedShare, mine.Coverage);
        }
        Assert.Null(client[courses[2]].Grade);

        // The programme average through the in-process builder the client's fallbacks use.
        var courseDtos = courses.Select(id => new CourseDto { Id = id, Semester = 1, Ects = id == courses[1] ? 10 : 5 }).ToList();
        var average = ProgrammeGrades.Calculate([], courseDtos, context);
        Assert.Equal(server.AverageGradeNative, average.Result.Grade);
    }
}
