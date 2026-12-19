// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Net;
using System.Net.Http.Json;
using StudyLife.Server.Auth;
using StudyLife.Server.Data;
using StudyLife.Server.Services;
using StudyLife.Shared;
using StudyLife.Shared.Grading;

namespace StudyLife.Server.Tests;

/// <summary>
/// The read-only add-on scope <c>Assessments.GetAll</c>: an API client granted it reads a course's
/// assessments and groups (GET /api/courses/{id}/assessments) and the programme's grading context
/// (GET /api/studyprograms/{id}/grading-context); without it both are 403, a foreign user's course
/// or programme is 404, and every write stays session-only (401 for a key, even one with the scope).
/// </summary>
public class AssessmentsReadScopeTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory;
    private readonly HttpClient _session;

    public AssessmentsReadScopeTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
        _session = factory.CreateClient();
    }

    private async Task<(int ProgramId, int CourseId)> CreateProgrammeWithAssessmentAsync()
    {
        var response = await _session.PostAsJsonAsync("/api/studyprograms", new CreateStudyProgramRequestDto
        {
            Name = $"Scope {Guid.NewGuid():N}",
            GradingScheme = GradingPresets.Germany with { Scale = GradeScale.Percentage, PassMark = 40m },
            Courses = new() { new() { Semester = 1, Name = "A", Ects = 5 } },
        });
        response.EnsureSuccessStatusCode();
        var summary = (await response.Content.ReadFromJsonAsync<StudyProgramSummaryDto>())!;
        var structure = (await _session.GetFromJsonAsync<StudyProgramStructureDto>($"/api/studyprograms/{summary.Id}/structure"))!;
        var course = structure.Courses[0].Id;
        var created = await _session.PostAsJsonAsync($"/api/courses/{course}/assessments",
            new AssessmentRequestDto { Name = "Exam", Weight = 60m, Score = 70m });
        created.EnsureSuccessStatusCode();
        return (summary.Id, course);
    }

    /// <summary>An API key for <paramref name="userId"/> (the seeded owner is 1) granted exactly <paramref name="scopes"/>.</summary>
    private async Task<HttpClient> AddOnAsync(string scopes, int userId = 1)
    {
        var key = Guid.NewGuid().ToString("N");
        await _factory.WithDbAsync(async db =>
        {
            db.ClientApiKeys.Add(new ClientApiKeyEntity
            {
                AuthUserId = userId,
                ClientId = "grades-addon",
                GrantedScopes = scopes,
                KeyHash = AuthSessionService.HashToken(key),
                CreatedAt = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        });
        return ApiKeyTestHelpers.CreateClientWithKey(_factory, key);
    }

    private async Task<int> NewUserAsync() => await _factory.WithDbAsync(async db =>
    {
        var user = new AuthUserEntity { DisplayName = "Other", CreatedAt = DateTime.UtcNow };
        db.AuthUsers.Add(user);
        await db.SaveChangesAsync();
        return user.Id;
    });

    [Fact]
    public void TheScope_IsPubliclyGrantable_AndCoversTheGradingContextOnly()
    {
        var scope = new ApiKeyScopes.Endpoint("Assessments", "GetAll");
        var granted = new HashSet<ApiKeyScopes.Endpoint> { scope };

        Assert.Contains(scope, ApiKeyScopes.PubliclyGrantable);
        Assert.True(ApiKeyScopes.Permits(granted, scope));
        Assert.True(ApiKeyScopes.Permits(granted, new("StudyPrograms", "GetGradingContext")));
        // Nothing else rides along: not the programme structure, not the write actions.
        Assert.False(ApiKeyScopes.Permits(granted, new("StudyPrograms", "Get")));
        Assert.False(ApiKeyScopes.Permits(granted, new("StudyPrograms", "Update")));
        Assert.False(ApiKeyScopes.Permits(granted, new("Assessments", "Create")));
        // The covered endpoint on its own is not a scope a client could be granted.
        Assert.DoesNotContain(new ApiKeyScopes.Endpoint("StudyPrograms", "GetGradingContext"), ApiKeyScopes.PubliclyGrantable);
        Assert.False(ApiKeyScopes.Permits(new HashSet<ApiKeyScopes.Endpoint>(), new("StudyPrograms", "GetGradingContext")));
    }

    [Fact]
    public async Task TokenWithTheScope_ReadsAssessmentsAndGradingContext()
    {
        var (programId, course) = await CreateProgrammeWithAssessmentAsync();
        using var addon = await AddOnAsync("Assessments.GetAll");

        var assessments = await addon.GetAsync($"/api/courses/{course}/assessments");
        var context = await addon.GetAsync($"/api/studyprograms/{programId}/grading-context");

        Assert.Equal(HttpStatusCode.OK, assessments.StatusCode);
        var body = (await assessments.Content.ReadFromJsonAsync<CourseAssessmentsDto>())!;
        Assert.Equal(course, body.CourseId);
        Assert.Equal(70m, Assert.Single(body.Assessments).Score);
        Assert.Equal(HttpStatusCode.OK, context.StatusCode);
        var grading = (await context.Content.ReadFromJsonAsync<GradingContext>())!;
        Assert.Equal(GradeScaleKind.Percentage, grading.Scheme.Scale.Kind);
        Assert.Contains(course, grading.Courses.Keys);
    }

    [Fact]
    public async Task TokenWithoutTheScope_Gets403_OnBothReads()
    {
        var (programId, course) = await CreateProgrammeWithAssessmentAsync();
        using var addon = await AddOnAsync("Courses.GetAll,CourseGoals.GetAll,StudyPrograms.Get");

        Assert.Equal(HttpStatusCode.Forbidden, (await addon.GetAsync($"/api/courses/{course}/assessments")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await addon.GetAsync($"/api/studyprograms/{programId}/grading-context")).StatusCode);
    }

    [Fact]
    public async Task TokenWithTheScope_StillCannotWrite_WritesStaySessionOnly()
    {
        var (_, course) = await CreateProgrammeWithAssessmentAsync();
        var existing = (await _session.GetFromJsonAsync<CourseAssessmentsDto>($"/api/courses/{course}/assessments"))!.Assessments[0];
        using var addon = await AddOnAsync("Assessments.GetAll");

        Assert.Equal(HttpStatusCode.Unauthorized, (await addon.PostAsJsonAsync($"/api/courses/{course}/assessments", new AssessmentRequestDto { Name = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await addon.PutAsJsonAsync($"/api/courses/{course}/assessments/{existing.Id}", new AssessmentRequestDto { Name = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await addon.DeleteAsync($"/api/courses/{course}/assessments/{existing.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await addon.PostAsJsonAsync($"/api/courses/{course}/assessment-groups", new AssessmentGroupRequestDto { Name = "g" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await addon.DeleteAsync($"/api/courses/{course}/assessment-groups/1")).StatusCode);
        // Nothing changed.
        Assert.Single((await _session.GetFromJsonAsync<CourseAssessmentsDto>($"/api/courses/{course}/assessments"))!.Assessments);
    }

    [Fact]
    public async Task TokenOfAnotherUser_GetsNotFound_ForForeignCourseAndProgramme()
    {
        var (programId, course) = await CreateProgrammeWithAssessmentAsync();
        using var foreign = await AddOnAsync("Assessments.GetAll", await NewUserAsync());

        Assert.Equal(HttpStatusCode.NotFound, (await foreign.GetAsync($"/api/courses/{course}/assessments")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await foreign.GetAsync($"/api/studyprograms/{programId}/grading-context")).StatusCode);
    }

    [Fact]
    public async Task SessionUsers_KeepReadingAsBefore()
    {
        var (programId, course) = await CreateProgrammeWithAssessmentAsync();

        Assert.Equal(HttpStatusCode.OK, (await _session.GetAsync($"/api/courses/{course}/assessments")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _session.GetAsync($"/api/studyprograms/{programId}/grading-context")).StatusCode);
    }

    [Fact]
    public async Task AnonymousRequests_AreStillUnauthorized()
    {
        var (programId, course) = await CreateProgrammeWithAssessmentAsync();
        using var anonymous = ApiKeyTestHelpers.CreateClientWithKey(_factory, null);

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/courses/{course}/assessments")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/studyprograms/{programId}/grading-context")).StatusCode);
    }

    [Fact]
    public async Task TheHardcodedKeySlots_DoNotReachTheGradingData()
    {
        // Ha/Ai/Mcp... are fixed, code-reviewed slots; none of them lists the scope, so the new reads stay
        // closed to them until a consumer actually needs it (and the map cites that consumer).
        foreach (var (slot, endpoints) in ApiKeyScopes.BySlot)
        {
            Assert.False(ApiKeyScopes.Permits(endpoints, new("Assessments", "GetAll")), slot);
            Assert.False(ApiKeyScopes.Permits(endpoints, new("StudyPrograms", "GetGradingContext")), slot);
        }
        await Task.CompletedTask;
    }
}
