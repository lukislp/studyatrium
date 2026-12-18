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
/// GET /api/studyprograms/{id}/structure and PUT /api/studyprograms/{id}: the structure edit.
/// Every test builds its own programme, so the class shares one factory.
/// </summary>
public class StudyProgramEditTests : IClassFixture<CustomWebApplicationFactory>
{
    private const int Offset = StudyProgramCatalog.CustomCourseIdOffset;
    private readonly CustomWebApplicationFactory _factory;
    private readonly HttpClient _client;

    public StudyProgramEditTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    /// <summary>Two groups (Wahl A quota 10, Wahl B quota 5) and three courses: Analysis (sem 1,
    /// mandatory, topics Limits+Series), Stochastik (sem 2, group Wahl A), Seminar (sem 3, group Wahl B).</summary>
    private async Task<StudyProgramStructureDto> CreateProgramAsync()
    {
        var response = await _client.PostAsJsonAsync("/api/studyprograms", new CreateStudyProgramRequestDto
        {
            Name = $"Edit {Guid.NewGuid():N}",
            Groups = new() { new() { Name = "Wahl A", EctsQuota = 10 }, new() { Name = "Wahl B", EctsQuota = 5 } },
            Courses = new()
            {
                new() { Semester = 1, Name = "Analysis", Ects = 6, Color = "#111111", Topics = new() { "Limits", "Series" } },
                new() { Semester = 2, Name = "Stochastik", Ects = 6, Group = "Wahl A" },
                new() { Semester = 3, Name = "Seminar", Ects = 4, Group = "Wahl B" },
            },
        });
        response.EnsureSuccessStatusCode();
        var summary = (await response.Content.ReadFromJsonAsync<StudyProgramSummaryDto>())!;
        return await GetStructureAsync(summary.Id);
    }

    private async Task<StudyProgramStructureDto> GetStructureAsync(int id) =>
        (await _client.GetFromJsonAsync<StudyProgramStructureDto>($"/api/studyprograms/{id}/structure"))!;

    /// <summary>The request that changes nothing: the structure as it is.</summary>
    private static UpdateStudyProgramRequestDto Unchanged(StudyProgramStructureDto s) => new()
    {
        Name = s.Name,
        Version = s.Version,
        Groups = s.Groups.Select(g => new UpdateStudyProgramGroupDto { Id = g.Id, Name = g.Name, EctsQuota = g.EctsQuota }).ToList(),
        Courses = s.Courses.Select(c => new UpdateStudyProgramCourseDto
        {
            Id = c.Id,
            Semester = c.Semester,
            Name = c.Name,
            Code = c.Code,
            Color = c.Color,
            Icon = c.Icon,
            Ects = c.Ects,
            Group = c.Group,
            Topics = c.Topics.Select(t => new StudyProgramTopicEditDto { Name = t }).ToList(),
        }).ToList(),
    };

    private Task<HttpResponseMessage> PutAsync(int id, UpdateStudyProgramRequestDto request) =>
        _client.PutAsJsonAsync($"/api/studyprograms/{id}", request);

    private async Task<StudyProgramStructureDto> UpdateOkAsync(int id, UpdateStudyProgramRequestDto request)
    {
        var response = await PutAsync(id, request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<StudyProgramStructureDto>())!;
    }

    [Fact]
    public async Task GetStructure_ReturnsGroupsAndCoursesWithPublicIds()
    {
        var s = await CreateProgramAsync();

        Assert.Equal(0, s.Version);
        Assert.Equal(new[] { "Wahl A", "Wahl B" }, s.Groups.Select(g => g.Name));
        Assert.Equal(new[] { "Analysis", "Stochastik", "Seminar" }, s.Courses.Select(c => c.Name));
        Assert.All(s.Courses, c => Assert.True(c.Id > Offset));
        Assert.Equal(new[] { "Limits", "Series" }, s.Courses[0].Topics);
        Assert.Equal("Wahl A", s.Courses[1].Group);
    }

    [Fact]
    public async Task Rename_ChangesNameAndBumpsVersion_AndTheCourseListFollows()
    {
        var s = await CreateProgramAsync();
        var request = Unchanged(s);
        request.Name = "  Renamed  ";

        var updated = await UpdateOkAsync(s.Id, request);

        Assert.Equal("Renamed", updated.Name);
        Assert.Equal(1, updated.Version);
        var detail = await _client.GetFromJsonAsync<StudyProgramDetailDto>($"/api/studyprograms/{s.Id}");
        Assert.Equal((1, "Renamed"), (detail!.Version, detail.Name));
        var list = await _client.GetFromJsonAsync<List<StudyProgramSummaryDto>>("/api/studyprograms");
        Assert.Equal(1, list!.Single(p => p.Id == s.Id).Version);
    }

    [Fact]
    public async Task AddCourse_GetsANewIdAndKeepsTheOthers()
    {
        var s = await CreateProgramAsync();
        var request = Unchanged(s);
        request.Courses.Add(new() { Semester = 4, Name = "Thesis", Ects = 12, Topics = new() { new() { Name = "Draft" } } });

        var updated = await UpdateOkAsync(s.Id, request);

        Assert.Equal(4, updated.Courses.Count);
        Assert.Equal(s.Courses.Select(c => c.Id), updated.Courses.Where(c => c.Name != "Thesis").Select(c => c.Id));
        var thesis = updated.Courses.Single(c => c.Name == "Thesis");
        Assert.True(thesis.Id > Offset && s.Courses.All(c => c.Id != thesis.Id));
        Assert.Equal(new[] { "Draft" }, thesis.Topics);
        var served = await _client.GetFromJsonAsync<List<CourseDto>>($"/api/courses?program={s.Id}&v={updated.Version}");
        Assert.Contains(served!, c => c.Id == thesis.Id);
    }

    [Fact]
    public async Task ChangeProperties_ArePersistedExactly()
    {
        var s = await CreateProgramAsync();
        var request = Unchanged(s);
        var course = request.Courses[0];
        course.Name = "Analysis I";
        course.Code = "MA1";
        course.Color = "#abcdef";
        course.Icon = "X";
        course.Ects = 9;
        course.Topics = new() { new() { Name = "Limits" }, new() { Name = "Integrals" } };

        var updated = await UpdateOkAsync(s.Id, request);

        var c = updated.Courses.Single(x => x.Id == course.Id);
        Assert.Equal(("Analysis I", "MA1", "#abcdef", "X", 9), (c.Name, c.Code, c.Color, c.Icon, c.Ects));
        Assert.Equal(new[] { "Limits", "Integrals" }, c.Topics);
    }

    [Fact]
    public async Task MoveBetweenSemesters_KeepsTheId()
    {
        var s = await CreateProgramAsync();
        var request = Unchanged(s);
        request.Courses[2].Semester = 1;

        var updated = await UpdateOkAsync(s.Id, request);

        var moved = updated.Courses.Single(c => c.Id == s.Courses[2].Id);
        Assert.Equal(1, moved.Semester);
        Assert.Equal(new[] { 1, 1, 2 }, updated.Courses.Select(c => c.Semester));
    }

    [Fact]
    public async Task GroupQuotaChange_AndRename_StayConsistentBetweenCoursesAndQuotas()
    {
        var s = await CreateProgramAsync();
        var request = Unchanged(s);
        request.Groups[0].EctsQuota = 3;
        request.Groups[0].Name = "Wahlbereich A";
        request.Courses[1].Group = "Wahlbereich A";

        var updated = await UpdateOkAsync(s.Id, request);

        Assert.Equal(s.Groups[0].Id, updated.Groups[0].Id);
        var detail = await _client.GetFromJsonAsync<StudyProgramDetailDto>($"/api/studyprograms/{s.Id}");
        Assert.Equal(3, detail!.GroupEctsQuotas["Wahlbereich A"]);
        Assert.DoesNotContain("Wahl A", detail.GroupEctsQuotas.Keys);
        var courses = await _client.GetFromJsonAsync<List<CourseDto>>($"/api/courses?program={s.Id}&v={updated.Version}");
        Assert.All(courses!.Where(c => c.Group != null), c => Assert.Contains(c.Group!, detail.GroupEctsQuotas.Keys));
        // The group's quota, not its courses, is what the total counts.
        Assert.Equal(6 + 3 + 5, CourseCatalog.CalcTotalEcts(courses!, detail.GroupEctsQuotas));
    }

    [Fact]
    public async Task RemovingAGroup_NoCourseNamesAnymore_Works_AndANamedOneIsRefused()
    {
        var s = await CreateProgramAsync();

        var refused = Unchanged(s);
        refused.Groups.RemoveAt(1); // Seminar still names "Wahl B"
        Assert.Equal(HttpStatusCode.BadRequest, (await PutAsync(s.Id, refused)).StatusCode);

        var allowed = Unchanged(s);
        allowed.Groups.RemoveAt(1);
        allowed.Courses[2].Group = null;
        var updated = await UpdateOkAsync(s.Id, allowed);
        Assert.Single(updated.Groups);
        Assert.Null(updated.Courses.Single(c => c.Id == s.Courses[2].Id).Group);
    }

    [Fact]
    public async Task LeavingOutACourse_IsRefusedAndChangesNothing()
    {
        var s = await CreateProgramAsync();
        var request = Unchanged(s);
        request.Courses.RemoveAt(2);

        var response = await PutAsync(s.Id, request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Seminar", await response.Content.ReadAsStringAsync());
        Assert.Equal(0, (await GetStructureAsync(s.Id)).Version);
        Assert.Equal(3, (await GetStructureAsync(s.Id)).Courses.Count);
    }

    [Fact]
    public async Task AnArchivedCourse_MayBeLeftOut_OrListed()
    {
        var s = await CreateProgramAsync();
        await _factory.WithDbAsync(async db =>
        {
            (await db.CustomCourses.SingleAsync(c => c.Id == s.Courses[2].Id - Offset)).ArchivedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
        });

        var leftOut = Unchanged(s);
        leftOut.Courses.RemoveAt(2);
        leftOut.Groups.RemoveAt(1); // the archived course is unlinked, not deleted
        var afterLeftOut = await UpdateOkAsync(s.Id, leftOut);
        var archived = afterLeftOut.Courses.Single(c => c.Id == s.Courses[2].Id);
        Assert.NotNull(archived.ArchivedAt);
        Assert.Null(archived.Group);

        var listed = Unchanged(afterLeftOut);
        var afterListed = await UpdateOkAsync(s.Id, listed);
        Assert.NotNull(afterListed.Courses.Single(c => c.Id == s.Courses[2].Id).ArchivedAt);
    }

    [Fact]
    public async Task StaleVersion_Is409WithTheCurrentStructure()
    {
        var s = await CreateProgramAsync();
        var first = Unchanged(s);
        first.Name = "Winner";
        await UpdateOkAsync(s.Id, first);

        var stale = Unchanged(s); // still based on version 0
        stale.Name = "Loser";
        var response = await PutAsync(s.Id, stale);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var current = await response.Content.ReadFromJsonAsync<StudyProgramStructureDto>();
        Assert.Equal(("Winner", 1), (current!.Name, current.Version));
        Assert.Equal("Winner", (await GetStructureAsync(s.Id)).Name);
    }

    [Fact]
    public async Task MissingVersion_Is400()
    {
        var s = await CreateProgramAsync();
        var request = Unchanged(s);
        request.Version = null;

        var response = await PutAsync(s.Id, request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Version is required", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task InvalidStructure_IsRefusedWithTheSharedMessages()
    {
        var s = await CreateProgramAsync();
        var request = Unchanged(s);
        request.Courses[0].Semester = 21;

        var response = await PutAsync(s.Id, request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("semester must be between 1 and 20", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ForeignIds_AndDuplicateIds_AreRefused()
    {
        var s = await CreateProgramAsync();
        var other = await CreateProgramAsync();

        var foreignCourse = Unchanged(s);
        foreignCourse.Courses[0].Id = other.Courses[0].Id;
        Assert.Equal(HttpStatusCode.BadRequest, (await PutAsync(s.Id, foreignCourse)).StatusCode);

        var foreignGroup = Unchanged(s);
        foreignGroup.Groups[0].Id = other.Groups[0].Id;
        Assert.Equal(HttpStatusCode.BadRequest, (await PutAsync(s.Id, foreignGroup)).StatusCode);

        var duplicate = Unchanged(s);
        duplicate.Courses[1].Id = duplicate.Courses[0].Id;
        Assert.Equal(HttpStatusCode.BadRequest, (await PutAsync(s.Id, duplicate)).StatusCode);
    }

    [Fact]
    public async Task EverythingThatReferencesACourse_KeepsItsCourseId()
    {
        var s = await CreateProgramAsync();
        var courseId = s.Courses[0].Id;
        await SeedRowsAsync(courseId, "Analysis", "#111111", completedTopics: "Limits");
        await _factory.WithDbAsync(async db =>
        {
            var settings = await db.Settings.GetOrCreateAsync(db);
            settings.SelectedCourseIds = courseId.ToString();
            settings.CompletedCourseIds = courseId.ToString();
            await db.SaveChangesAsync();
        });

        var request = Unchanged(s);
        request.Courses[0].Name = "Analysis I";
        request.Courses[0].Semester = 2;
        await UpdateOkAsync(s.Id, request);

        await _factory.WithDbAsync(async db =>
        {
            Assert.Equal(1, await db.Sessions.CountAsync(x => x.CourseId == courseId));
            Assert.Equal(1, await db.CourseGoals.CountAsync(x => x.CourseId == courseId));
            Assert.Equal(1, await db.Notes.CountAsync(x => x.CourseId == courseId));
            Assert.Equal(1, await db.SessionTemplates.CountAsync(x => x.CourseId == courseId));
            Assert.Equal(1, await db.CourseResources.CountAsync(x => x.CourseId == courseId));
            var settings = await db.Settings.SingleAsync();
            Assert.Equal(courseId.ToString(), settings.SelectedCourseIds);
            Assert.Equal(courseId.ToString(), settings.CompletedCourseIds);
        });
    }

    [Fact]
    public async Task RenameAndRecolour_UpdateEveryCopy_AndTheIcsFeed()
    {
        var s = await CreateProgramAsync();
        var courseId = s.Courses[0].Id;
        var untouchedId = s.Courses[1].Id;
        await SeedRowsAsync(courseId, "Analysis", "#111111");
        await SeedRowsAsync(untouchedId, "Stochastik", "#222222");

        var request = Unchanged(s);
        request.Courses[0].Name = "Analysis I";
        request.Courses[0].Color = "#abcdef";
        await UpdateOkAsync(s.Id, request);

        await _factory.WithDbAsync(async db =>
        {
            var session = await db.Sessions.SingleAsync(x => x.CourseId == courseId);
            Assert.Equal(("Analysis I", "#abcdef"), (session.CourseName, session.CourseColor));
            Assert.Equal("Analysis I", (await db.CourseGoals.SingleAsync(x => x.CourseId == courseId)).CourseName);
            var template = await db.SessionTemplates.SingleAsync(x => x.CourseId == courseId);
            Assert.Equal(("Analysis I", "#abcdef"), (template.CourseName, template.CourseColor));
            // another course is not touched
            Assert.Equal("Stochastik", (await db.Sessions.SingleAsync(x => x.CourseId == untouchedId)).CourseName);
        });
        var ics = await _factory.WithServiceAsync<ISessionService, string>((sessions, _) => sessions.BuildIcsAsync());
        Assert.Contains("SUMMARY:Analysis I", ics);
        Assert.DoesNotContain("SUMMARY:Analysis\r\n", ics);
    }

    [Fact]
    public async Task ChangingOnlyOtherProperties_LeavesTheCopiesAlone()
    {
        var s = await CreateProgramAsync();
        var courseId = s.Courses[0].Id;
        await SeedRowsAsync(courseId, "Stale copy", "#010101");

        var request = Unchanged(s);
        request.Courses[0].Ects = 8;
        await UpdateOkAsync(s.Id, request);

        await _factory.WithDbAsync(async db =>
            Assert.Equal("Stale copy", (await db.Sessions.SingleAsync(x => x.CourseId == courseId)).CourseName));
    }

    [Fact]
    public async Task TopicRename_KeepsItsTick_AndASwapWorks()
    {
        var s = await CreateProgramAsync();
        var courseId = s.Courses[0].Id;
        await SeedRowsAsync(courseId, "Analysis", "#111111", completedTopics: "Limits");

        var request = Unchanged(s);
        request.Courses[0].Topics = new()
        {
            new() { Name = "Limits and continuity", PreviousName = "Limits" },
            new() { Name = "Series" },
        };
        await UpdateOkAsync(s.Id, request);
        await _factory.WithDbAsync(async db =>
            Assert.Equal("Limits and continuity", (await db.CourseGoals.SingleAsync(g => g.CourseId == courseId)).CompletedTopics));

        // swap two names in one edit: both ticks move with their topic
        await _factory.WithDbAsync(async db =>
        {
            (await db.CourseGoals.SingleAsync(g => g.CourseId == courseId)).CompletedTopics = "Limits and continuity,Series";
            await db.SaveChangesAsync();
        });
        var structure = await GetStructureAsync(s.Id);
        var swap = Unchanged(structure);
        swap.Courses[0].Topics = new()
        {
            new() { Name = "Series", PreviousName = "Limits and continuity" },
            new() { Name = "Limits and continuity", PreviousName = "Series" },
        };
        await UpdateOkAsync(s.Id, swap);
        await _factory.WithDbAsync(async db =>
            Assert.Equal("Series,Limits and continuity", (await db.CourseGoals.SingleAsync(g => g.CourseId == courseId)).CompletedTopics));
    }

    [Fact]
    public async Task TopicRename_OfAnUnknownTopic_IsRefused()
    {
        var s = await CreateProgramAsync();
        var request = Unchanged(s);
        request.Courses[0].Topics = new() { new() { Name = "New", PreviousName = "Does not exist" } };

        Assert.Equal(HttpStatusCode.BadRequest, (await PutAsync(s.Id, request)).StatusCode);
    }

    [Fact]
    public async Task EctsAndAverage_FollowTheEdit()
    {
        var s = await CreateProgramAsync();
        var request = Unchanged(s);
        request.Courses[0].Ects = 10;
        request.Courses[2].Ects = 1;
        var updated = await UpdateOkAsync(s.Id, request);

        var detail = await _client.GetFromJsonAsync<StudyProgramDetailDto>($"/api/studyprograms/{s.Id}");
        var courses = (await _client.GetFromJsonAsync<List<CourseDto>>($"/api/courses?program={s.Id}&v={updated.Version}"))!;
        // 10 mandatory + the quotas of Wahl A (10) and Wahl B (5)
        Assert.Equal(25, CourseCatalog.CalcTotalEcts(courses, detail!.GroupEctsQuotas));
        Assert.Equal(10 + 6, CourseCatalog.CalcEctsEarned(courses, new[] { courses[0].Id, courses[1].Id }, detail.GroupEctsQuotas));
        var average = StudyMetrics.CalcAverageGrade(new[]
        {
            new CourseGoalDto { CourseId = courses[0].Id, Grade = 1.0m },
            new CourseGoalDto { CourseId = courses[1].Id, Grade = 2.0m },
        }, courses);
        Assert.Equal(Math.Round((1.0m * 10 + 2.0m * 6) / 16, 1), Math.Round((decimal)average!.Value, 1));
    }

    [Fact]
    public async Task AnotherUsersProgramme_Is404ForBothEndpoints()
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

        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/studyprograms/{s.Id}/structure")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PutAsJsonAsync($"/api/studyprograms/{s.Id}", Unchanged(s))).StatusCode);
        Assert.Equal(0, (await GetStructureAsync(s.Id)).Version);
    }

    [Fact]
    public async Task TheBuiltInProgramme_CannotBeEdited()
    {
        var request = new UpdateStudyProgramRequestDto
        {
            Name = "Hacked",
            Version = 0,
            Courses = new() { new() { Semester = 1, Name = "x", Ects = 5 } },
        };

        Assert.Equal(HttpStatusCode.NotFound, (await PutAsync(0, request)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/api/studyprograms/0/structure")).StatusCode);
        var list = await _client.GetFromJsonAsync<List<StudyProgramSummaryDto>>("/api/studyprograms");
        Assert.DoesNotContain(list!, p => p.Name == "Hacked");
    }

    [Fact]
    public async Task Update_PublishesTheWebhookEvent_AndBumpsTheCaches()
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
        var service = ActivatorUtilities.CreateInstance<StudyProgramService>(scope.ServiceProvider, client);

        var request = Unchanged(s);
        request.Courses[0].Name = "Renamed for the event";
        var result = await service.UpdateAsync(s.Id, request);

        Assert.Equal(ServiceOutcome.Success, result.Outcome);
        Assert.Equal(settingsBefore + 1, await settingsVersion.GetAsync(1));
        Assert.Equal(historyBefore + 1, await historyVersion.GetAsync(1));
        for (var i = 0; i < 100 && !hooks.Requests.Any(r => r.Uri.EndsWith("/internal/events")); i++)
            await Task.Delay(50); // the publish is fire-and-forget
        var published = Assert.Single(hooks.Requests, r => r.Uri.EndsWith("/internal/events"));
        Assert.Contains("\"event_type\":\"study_program.updated\"", published.Body);
        Assert.Contains($"\"id\":{s.Id}", published.Body);
        Assert.Contains("\"version\":1", published.Body);
    }

    /// <summary>One row of every kind that references a course by its public id (and the three
    /// that also copy its name/colour).</summary>
    private Task SeedRowsAsync(int courseId, string name, string color, string completedTopics = "") =>
        _factory.WithDbAsync(async db =>
        {
            var now = DateTime.UtcNow;
            db.Sessions.Add(new StudySessionEntity
            {
                AuthUserId = 1,
                CourseId = courseId,
                CourseName = name,
                CourseColor = color,
                StartTime = now.AddDays(1),
                EndTime = now.AddDays(1).AddHours(1),
            });
            db.CourseGoals.Add(new CourseGoalEntity { AuthUserId = 1, CourseId = courseId, CourseName = name, CompletedTopics = completedTopics });
            db.Notes.Add(new NoteEntity { AuthUserId = 1, Title = "n", CourseId = courseId, CreatedAt = now, UpdatedAt = now });
            db.SessionTemplates.Add(new SessionTemplateEntity
            {
                AuthUserId = 1,
                Name = "t",
                CourseId = courseId,
                CourseName = name,
                CourseColor = color,
                CreatedAt = now,
            });
            db.CourseResources.Add(new CourseResourceEntity
            {
                AuthUserId = 1,
                CourseId = courseId,
                Title = "r",
                Url = "https://example.com",
                CreatedAt = now,
            });
            await db.SaveChangesAsync();
        });
}
