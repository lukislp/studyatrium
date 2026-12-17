// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using StudyLife.Server.Configuration;
using StudyLife.Server.Data;
using StudyLife.Server.Services;
using StudyLife.Shared;

namespace StudyLife.Server.Tests;

/// <summary>
/// Archive, restore, impact preview and delete of ONE saved course of a custom programme
/// (/api/studyprograms/{id}/courses/{courseId}/...), the delete cascade, and what an archived
/// course refuses (new links) or still allows (reading its history).
/// </summary>
public class StudyProgramCourseLifecycleTests : IClassFixture<CustomWebApplicationFactory>
{
    private const int Offset = StudyProgramCatalog.CustomCourseIdOffset;
    private readonly CustomWebApplicationFactory _factory;
    private readonly HttpClient _client;

    public StudyProgramCourseLifecycleTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    private async Task<StudyProgramStructureDto> CreateProgramAsync(int courses = 3)
    {
        var response = await _client.PostAsJsonAsync("/api/studyprograms", new CreateStudyProgramRequestDto
        {
            Name = $"Lifecycle {Guid.NewGuid():N}",
            Courses = Enumerable.Range(1, courses)
                .Select(i => new CreateStudyProgramCourseDto { Semester = i, Name = $"Kurs {i}", Ects = 5 * i })
                .ToList(),
        });
        response.EnsureSuccessStatusCode();
        var summary = (await response.Content.ReadFromJsonAsync<StudyProgramSummaryDto>())!;
        return await GetStructureAsync(summary.Id!.Value);
    }

    private async Task<StudyProgramStructureDto> GetStructureAsync(int id) =>
        (await _client.GetFromJsonAsync<StudyProgramStructureDto>($"/api/studyprograms/{id}/structure"))!;

    private static string Url(int programId, int courseId, string? action = null) =>
        $"/api/studyprograms/{programId}/courses/{courseId}" + (action == null ? "" : "/" + action);

    private async Task<StudyProgramStructureDto> PostOkAsync(int programId, int courseId, string action)
    {
        var response = await _client.PostAsync(Url(programId, courseId, action), null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<StudyProgramStructureDto>())!;
    }

    /// <summary>One row of every table that references a course, plus a second note that only
    /// points at the session, a reminder marker per kind and a running timer.</summary>
    private Task SeedRowsAsync(int courseId, int? otherCourseId = null) =>
        _factory.WithDbAsync(async db =>
        {
            var now = DateTime.UtcNow;
            var session = new StudySessionEntity
            {
                AuthUserId = 1,
                CourseId = courseId,
                CourseName = "x",
                CourseColor = "#111111",
                StartTime = now.AddDays(-2).AddHours(-3 * (courseId - Offset)),
                EndTime = now.AddDays(-2).AddHours(-3 * (courseId - Offset) + 1),
                IsCompleted = true,
            };
            db.Sessions.Add(session);
            db.CourseGoals.Add(new CourseGoalEntity { AuthUserId = 1, CourseId = courseId, CourseName = "x", Grade = 1.7m });
            db.Notes.Add(new NoteEntity { AuthUserId = 1, Title = "n", CourseId = courseId, CreatedAt = now, UpdatedAt = now });
            db.SessionTemplates.Add(new SessionTemplateEntity { AuthUserId = 1, Name = "t", CourseId = courseId, CourseName = "x", CourseColor = "#111111", CreatedAt = now });
            db.CourseResources.Add(new CourseResourceEntity { AuthUserId = 1, CourseId = courseId, Title = "r", Url = "https://example.com", CreatedAt = now });
            await db.SaveChangesAsync();

            // A note of ANOTHER course that merely points at the deleted session survives, unlinked.
            db.Notes.Add(new NoteEntity
            {
                AuthUserId = 1,
                Title = "bystander",
                CourseId = otherCourseId,
                SessionId = session.Id,
                CreatedAt = now,
                UpdatedAt = now,
            });
            db.SentReminders.Add(new SentReminderEntity { AuthUserId = 1, Key = $"{session.Id}:reminder1", SentAt = now });
            db.SentReminders.Add(new SentReminderEntity { AuthUserId = 1, Key = $"coursegoal:{courseId}:reminder7d", SentAt = now });
            await db.SaveChangesAsync();
        });

    [Fact]
    public async Task Archive_MarksTheCourse_BumpsTheVersion_AndKeepsItsData()
    {
        var s = await CreateProgramAsync();
        var courseId = s.Courses[0].Id;
        await SeedRowsAsync(courseId);

        var after = await PostOkAsync(s.Id, courseId, "archive");

        Assert.Equal(s.Version + 1, after.Version);
        Assert.NotNull(after.Courses.Single(c => c.Id == courseId).ArchivedAt);
        Assert.All(after.Courses.Where(c => c.Id != courseId), c => Assert.Null(c.ArchivedAt));
        await _factory.WithDbAsync(async db => Assert.Equal(1, await db.Sessions.CountAsync(x => x.CourseId == courseId)));
        var served = await _client.GetFromJsonAsync<List<CourseDto>>($"/api/courses?program={s.Id}&v={after.Version}");
        Assert.NotNull(served!.Single(c => c.Id == courseId).ArchivedAt);
    }

    [Fact]
    public async Task Restore_ClearsTheMark_AndBothAreIdempotent()
    {
        var s = await CreateProgramAsync();
        var courseId = s.Courses[1].Id;

        var archived = await PostOkAsync(s.Id, courseId, "archive");
        var again = await PostOkAsync(s.Id, courseId, "archive");
        Assert.Equal(archived.Version, again.Version); // nothing changed, nothing bumped

        var restored = await PostOkAsync(s.Id, courseId, "restore");
        Assert.Null(restored.Courses.Single(c => c.Id == courseId).ArchivedAt);
        Assert.Equal(archived.Version + 1, restored.Version);
        var restoredAgain = await PostOkAsync(s.Id, courseId, "restore");
        Assert.Equal(restored.Version, restoredAgain.Version);
    }

    [Fact]
    public async Task Archive_MakesAStaleEditorGetA409OnItsNextSave()
    {
        var s = await CreateProgramAsync();
        await PostOkAsync(s.Id, s.Courses[0].Id, "archive");

        var stale = await _client.PutAsJsonAsync($"/api/studyprograms/{s.Id}", new UpdateStudyProgramRequestDto
        {
            Name = s.Name,
            Version = s.Version,
            Groups = new(),
            Courses = s.Courses.Select(c => new UpdateStudyProgramCourseDto { Id = c.Id, Semester = c.Semester, Name = c.Name, Ects = c.Ects }).ToList(),
        });

        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
    }

    [Fact]
    public async Task Impact_CountsEveryKindOfRow()
    {
        var s = await CreateProgramAsync();
        var courseId = s.Courses[0].Id;
        await SeedRowsAsync(courseId);

        var impact = (await _client.GetFromJsonAsync<StudyProgramCourseImpactDto>(Url(s.Id, courseId, "impact")))!;

        Assert.Equal(courseId, impact.CourseId);
        Assert.Equal("Kurs 1", impact.Name);
        Assert.Equal((1, 1, 1, true, 1, 1), (impact.Sessions, impact.Notes, impact.Goals, impact.HasGrade, impact.SessionTemplates, impact.Resources));
        Assert.Equal(5, impact.Total);
    }

    [Fact]
    public async Task Impact_OfAnEmptyCourse_IsAllZero()
    {
        var s = await CreateProgramAsync();

        var impact = (await _client.GetFromJsonAsync<StudyProgramCourseImpactDto>(Url(s.Id, s.Courses[2].Id, "impact")))!;

        Assert.Equal(0, impact.Total);
        Assert.False(impact.HasGrade);
    }

    [Fact]
    public async Task Delete_RemovesTheCourseAndEverythingThatReferencesIt_InOneGo()
    {
        var s = await CreateProgramAsync();
        var courseId = s.Courses[0].Id;
        var keptId = s.Courses[1].Id;
        await SeedRowsAsync(courseId, otherCourseId: keptId);
        await SeedRowsAsync(keptId);
        await _factory.WithDbAsync(async db =>
        {
            var settings = await db.Settings.GetOrCreateAsync(db);
            settings.SelectedCourseIds = $"{courseId},{keptId}";
            settings.CompletedCourseIds = $"{courseId}";
            await db.SaveChangesAsync();
        });

        var response = await _client.DeleteAsync(Url(s.Id, courseId));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var after = (await response.Content.ReadFromJsonAsync<StudyProgramStructureDto>())!;
        Assert.DoesNotContain(after.Courses, c => c.Id == courseId);
        Assert.Equal(s.Version + 1, after.Version);
        await _factory.WithDbAsync(async db =>
        {
            Assert.Equal(0, await db.Sessions.CountAsync(x => x.CourseId == courseId));
            Assert.Equal(0, await db.Notes.CountAsync(x => x.CourseId == courseId));
            Assert.Equal(0, await db.CourseGoals.CountAsync(x => x.CourseId == courseId));
            Assert.Equal(0, await db.SessionTemplates.CountAsync(x => x.CourseId == courseId));
            Assert.Equal(0, await db.CourseResources.CountAsync(x => x.CourseId == courseId));
            Assert.False(await db.SentReminders.AnyAsync(r => r.Key == $"coursegoal:{courseId}:reminder7d"));
            // the other course keeps all of its own rows
            Assert.Equal(1, await db.Sessions.CountAsync(x => x.CourseId == keptId));
            Assert.Equal(1, await db.CourseGoals.CountAsync(x => x.CourseId == keptId));
            Assert.True(await db.SentReminders.AnyAsync(r => r.Key == $"coursegoal:{keptId}:reminder7d"));
            // the note of the other course lost only its link to the deleted session
            var bystander = await db.Notes.SingleAsync(n => n.Title == "bystander" && n.CourseId == keptId);
            Assert.Null(bystander.SessionId);
            Assert.Equal(0, await db.SentReminders.CountAsync(r => r.Key.EndsWith(":reminder1") && !r.Key.StartsWith("coursegoal:")
                && db.Sessions.All(x => x.Id.ToString() != r.Key.Substring(0, r.Key.IndexOf(":")))));
            var settings = await db.Settings.SingleAsync();
            Assert.Equal(keptId.ToString(), settings.SelectedCourseIds);
            Assert.Equal("", settings.CompletedCourseIds);
            Assert.Equal(0, await db.CustomCourses.CountAsync(c => c.Id == courseId - Offset));
        });
    }

    [Fact]
    public async Task Delete_OfAnEmptyCourse_JustWorks()
    {
        var s = await CreateProgramAsync();

        var response = await _client.DeleteAsync(Url(s.Id, s.Courses[2].Id));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, (await GetStructureAsync(s.Id)).Courses.Count);
    }

    [Fact]
    public async Task Delete_OfTheLastCourse_IsRefused_ButAnArchivedOneCountsAsACourse()
    {
        var s = await CreateProgramAsync(courses: 2);
        await PostOkAsync(s.Id, s.Courses[0].Id, "archive");

        // one archived + one active course remain: the active one may be deleted (the archived stays)
        Assert.Equal(HttpStatusCode.OK, (await _client.DeleteAsync(Url(s.Id, s.Courses[1].Id))).StatusCode);
        // the archived one is now the only course
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.DeleteAsync(Url(s.Id, s.Courses[0].Id))).StatusCode);
        Assert.Single((await GetStructureAsync(s.Id)).Courses);
    }

    [Fact]
    public async Task AProgrammeWhoseCoursesAreAllArchived_CanStillBeRenamed()
    {
        var s = await CreateProgramAsync(courses: 2);
        await PostOkAsync(s.Id, s.Courses[0].Id, "archive");
        var current = await PostOkAsync(s.Id, s.Courses[1].Id, "archive");

        var rename = await _client.PutAsJsonAsync($"/api/studyprograms/{s.Id}", new UpdateStudyProgramRequestDto
        {
            Name = "Only archive",
            Version = current.Version,
            Groups = new(),
            Courses = new(), // archived courses may be left out: nothing active to list
        });

        Assert.Equal(HttpStatusCode.OK, rename.StatusCode);
        var after = (await rename.Content.ReadFromJsonAsync<StudyProgramStructureDto>())!;
        Assert.Equal("Only archive", after.Name);
        Assert.Equal(2, after.Courses.Count(c => c.ArchivedAt != null));
    }

    [Fact]
    public async Task Endpoints_AnswerNotFoundForBuiltInForeignAndUnknownCourses()
    {
        var s = await CreateProgramAsync(courses: 1);
        var other = await CreateProgramAsync(courses: 1);
        var foreign = other.Courses[0].Id;

        foreach (var (programId, courseId) in new[] { (0, 1), (0, 62), (s.Id, 1), (s.Id, Offset), (s.Id, Offset + 99999), (s.Id, foreign), (99999, s.Courses[0].Id) })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await _client.PostAsync(Url(programId, courseId, "archive"), null)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await _client.PostAsync(Url(programId, courseId, "restore"), null)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync(Url(programId, courseId, "impact"))).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await _client.DeleteAsync(Url(programId, courseId))).StatusCode);
        }
        Assert.Null((await GetStructureAsync(other.Id)).Courses[0].ArchivedAt);
    }

    [Fact]
    public async Task AnotherUsersProgramme_IsNotFound()
    {
        var s = await CreateProgramAsync();
        var token = await _factory.WithDbAsync(async db =>
        {
            var user = new AuthUserEntity { DisplayName = "Other", CreatedAt = DateTime.UtcNow };
            db.AuthUsers.Add(user);
            await db.SaveChangesAsync();
            var issued = AuthSessionService.IssueSession(db, user.Id, DateTime.UtcNow);
            await db.SaveChangesAsync();
            return issued;
        });
        var other = ApiKeyTestHelpers.CreateClientWithKey(_factory, null);
        other.DefaultRequestHeaders.Add(AuthSessionService.TokenHeaderName, token);
        var courseId = s.Courses[0].Id;

        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsync(Url(s.Id, courseId, "archive"), null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(Url(s.Id, courseId, "impact"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync(Url(s.Id, courseId))).StatusCode);
        Assert.Null((await GetStructureAsync(s.Id)).Courses[0].ArchivedAt);
    }

    [Fact]
    public async Task TheEndpoints_AreSessionOnly_AnApiKeyIsDenied()
    {
        var s = await CreateProgramAsync();
        var generated = await _client.PostAsync("/api/settings/ha-api-key/generate", null);
        var apiKey = (await generated.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>())!["apiKey"]!.GetValue<string>();
        using var withKey = ApiKeyTestHelpers.CreateClientWithKey(_factory, apiKey);

        var courseId = s.Courses[0].Id;
        foreach (var response in new[]
        {
            await withKey.PostAsync(Url(s.Id, courseId, "archive"), null),
            await withKey.PostAsync(Url(s.Id, courseId, "restore"), null),
            await withKey.GetAsync(Url(s.Id, courseId, "impact")),
            await withKey.DeleteAsync(Url(s.Id, courseId)),
        })
            Assert.True(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden, $"was {response.StatusCode}");
        Assert.Null((await GetStructureAsync(s.Id)).Courses[0].ArchivedAt);
    }

    [Fact]
    public async Task Archive_Restore_Delete_PublishTheirWebhookEvents_AndBumpTheCaches()
    {
        var s = await CreateProgramAsync();
        var hooks = new AiKeyOutboxTestStubHandler(r => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(r.Method == HttpMethod.Get ? "[{\"id\":\"w1\"}]" : "{}"),
        });
        var client = new WebhooksProxyClient(
            TestOptions.For<StudyLifeWebhooksOptions>(("StudyLifeWebhooks:BaseUrl", "https://hooks.test"), ("StudyLifeWebhooks:SharedSecret", "s")),
            NullLogger<WebhooksProxyClient>.Instance, new HttpClient(hooks));
        using var scope = _factory.Services.CreateScope();
        var settingsVersion = scope.ServiceProvider.GetRequiredService<SettingsCacheVersion>();
        var historyVersion = scope.ServiceProvider.GetRequiredService<SessionHistoryCacheVersion>();
        var settingsBefore = await settingsVersion.GetAsync(1);
        var historyBefore = await historyVersion.GetAsync(1);
        var service = ActivatorUtilities.CreateInstance<StudyProgramCourseService>(scope.ServiceProvider, client);
        var courseId = s.Courses[0].Id;

        Assert.Equal(ServiceOutcome.Success, (await service.ArchiveAsync(s.Id, courseId)).Outcome);
        Assert.Equal(ServiceOutcome.Success, (await service.RestoreAsync(s.Id, courseId)).Outcome);
        Assert.Equal(ServiceOutcome.Success, (await service.DeleteAsync(s.Id, courseId)).Outcome);

        Assert.Equal(settingsBefore + 3, await settingsVersion.GetAsync(1));
        Assert.Equal(historyBefore + 3, await historyVersion.GetAsync(1));
        for (var i = 0; i < 100 && hooks.Requests.Count(r => r.Uri.EndsWith("/internal/events")) < 3; i++)
            await Task.Delay(50); // the publish is fire-and-forget
        var bodies = hooks.Requests.Where(r => r.Uri.EndsWith("/internal/events")).Select(r => r.Body).ToList();
        Assert.Contains(bodies, b => b.Contains("\"event_type\":\"study_program.course_archived\"") && b.Contains($"\"courseId\":{courseId}"));
        Assert.Contains(bodies, b => b.Contains("\"event_type\":\"study_program.course_restored\""));
        Assert.Contains(bodies, b => b.Contains("\"event_type\":\"study_program.course_deleted\"") && b.Contains("\"removedItems\":0"));
    }

    [Fact]
    public void TheCascadeKnowsEveryEntityThatCarriesACourseId()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<StudyLifeDb>();

        var carriers = db.Model.GetEntityTypes()
            .Where(e => e.FindProperty("CourseId") != null)
            .Select(e => e.ClrType)
            .ToHashSet();

        // CustomCourses is the course itself (its id is the stored one, no CourseId column).
        Assert.Equal(CourseDataCascade.ReferencingEntityTypes.ToHashSet(), carriers);
    }

    // --- archived courses take no new work, but their history stays readable and editable -------

    private async Task<(int ProgramId, int CourseId)> ArchivedCourseWithRowsAsync()
    {
        var s = await CreateProgramAsync();
        var courseId = s.Courses[0].Id;
        await SeedRowsAsync(courseId);
        await PostOkAsync(s.Id, courseId, "archive");
        // The programme must be the active one for CourseId lookups of the resolver.
        await _factory.WithDbAsync(async db =>
        {
            var settings = await db.Settings.GetOrCreateAsync(db);
            settings.ActiveStudyProgramId = s.Id;
            await db.SaveChangesAsync();
        });
        return (s.Id, courseId);
    }

    private static StudySessionDto NewSession(int courseId) => new()
    {
        CourseId = courseId,
        CourseName = "Kurs",
        StartTime = DateTime.UtcNow.AddDays(1),
        EndTime = DateTime.UtcNow.AddDays(1).AddHours(1),
    };

    [Fact]
    public async Task AnArchivedCourse_RefusesNewSessionsGoalsTemplatesResourcesNotesAndExamPlans()
    {
        var (_, courseId) = await ArchivedCourseWithRowsAsync();

        var session = await _client.PostAsJsonAsync("/api/sessions", NewSession(courseId));
        Assert.Equal(HttpStatusCode.BadRequest, session.StatusCode);
        var body = await session.Content.ReadAsStringAsync();
        Assert.True(body.Contains("archived"), body);

        var template = await _client.PostAsJsonAsync("/api/sessiontemplates", new SessionTemplateDto { Name = "n", CourseId = courseId, CourseName = "Kurs" });
        Assert.Equal(HttpStatusCode.BadRequest, template.StatusCode);

        var resource = await _client.PostAsJsonAsync("/api/courseresources", new CourseResourceDto { CourseId = courseId, Title = "r", Url = "https://example.com/x" });
        Assert.Equal(HttpStatusCode.BadRequest, resource.StatusCode);

        var note = await _client.PostAsJsonAsync("/api/notes", new NoteDto { Title = "t", Content = "c", CourseId = courseId });
        Assert.Equal(HttpStatusCode.BadRequest, note.StatusCode);

        var plan = await _client.PostAsJsonAsync("/api/planner/exam-plan", new ExamPlanRequestDto { CourseId = courseId, ExamDate = DateTime.UtcNow.AddDays(20), TotalHours = 4 });
        Assert.Equal(HttpStatusCode.BadRequest, plan.StatusCode);
    }

    [Fact]
    public async Task AnArchivedCourse_StillAllowsEditingItsExistingSessionAndGoal()
    {
        var (_, courseId) = await ArchivedCourseWithRowsAsync();

        var sessionId = await _factory.WithDbAsync(db => db.Sessions.Where(x => x.CourseId == courseId).Select(x => x.Id).SingleAsync());
        var session = (await _client.GetFromJsonAsync<List<StudySessionDto>>("/api/sessions"))!.Single(x => x.Id == sessionId);
        session.Notes = "edited later";
        var update = await _client.PutAsJsonAsync($"/api/sessions/{sessionId}", session);
        Assert.True(update.StatusCode == HttpStatusCode.OK, await update.Content.ReadAsStringAsync());

        var goal = new CourseGoalDto { CourseId = courseId, CourseName = "x", Grade = 1.3m };
        Assert.Equal(HttpStatusCode.OK, (await _client.PutAsJsonAsync($"/api/coursegoals/{courseId}", goal)).StatusCode);

        // reading is unaffected
        Assert.Contains(await _client.GetFromJsonAsync<List<StudySessionDto>>("/api/sessions") ?? new(), x => x.CourseId == courseId);
    }

    [Fact]
    public async Task ARestoredCourse_TakesNewWorkAgain()
    {
        var (programId, courseId) = await ArchivedCourseWithRowsAsync();
        await PostOkAsync(programId, courseId, "restore");

        var session = await _client.PostAsJsonAsync("/api/sessions", NewSession(courseId));

        Assert.True(session.StatusCode == HttpStatusCode.OK, await session.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ArchivedCoursesLeaveTheEctsAndAverage_ButNotTheStudyTime()
    {
        var s = await CreateProgramAsync(courses: 2); // 5 + 10 ECTS
        var archivedId = s.Courses[1].Id;
        await SeedRowsAsync(archivedId);
        await PostOkAsync(s.Id, archivedId, "archive");

        var courses = (await _client.GetFromJsonAsync<List<CourseDto>>($"/api/courses?program={s.Id}&v=99"))!;
        var detail = (await _client.GetFromJsonAsync<StudyProgramDetailDto>($"/api/studyprograms/{s.Id}"))!;

        Assert.Equal(5, CourseCatalog.CalcTotalEcts(courses, detail.GroupEctsQuotas));
        Assert.Equal(0, CourseCatalog.CalcEctsEarned(courses, new[] { archivedId }, detail.GroupEctsQuotas));
        Assert.Empty(StudyMetrics.GradedCourses(new[] { new CourseGoalDto { CourseId = archivedId, Grade = 1.0m } }, courses));
        var sessions = (await _client.GetFromJsonAsync<List<StudySessionDto>>("/api/sessions"))!;
        var hours = StudyMetrics.CalcCourseHours(courses, new[] { archivedId }, Array.Empty<int>(), sessions, DateTime.UtcNow);
        Assert.Contains(hours, h => h.Course.Id == archivedId && h.Hours > 0);
    }
}
