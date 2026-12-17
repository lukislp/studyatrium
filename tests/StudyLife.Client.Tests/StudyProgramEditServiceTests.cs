// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Net;
using System.Net.Http.Json;
using StudyLife.Client.Models;
using StudyLife.Client.Services;
using StudyLife.Shared;

namespace StudyLife.Client.Tests;

/// <summary>The editor's two calls and what a saved edit makes the rest of the app do.</summary>
public class StudyProgramEditServiceTests
{
    private const int ProgramId = 7;

    private static StudyProgramStructureDto Structure(int version) => new()
    {
        Id = ProgramId,
        Name = "Mine",
        Version = version,
        Courses = [new() { Id = 100001, Semester = 1, Name = $"Course v{version}", Ects = 5 }],
    };

    private static HttpResponseMessage Json(HttpStatusCode status, object body) => new(status) { Content = JsonContent.Create(body) };

    private static (StudyProgramEditService Service, AppStateService State, ScriptedServer Server) Create(ScriptedServer server)
    {
        var state = AiConsentFixtures.NewAppState(server);
        var http = new HttpClient(server) { BaseAddress = new Uri("https://studylife.test/") };
        return (new StudyProgramEditService(http, state), state, server);
    }

    private static UpdateStudyProgramRequestDto Request(int version) => new()
    {
        Name = "Mine",
        Version = version,
        Courses = [new() { Id = 100001, Semester = 1, Name = "Course", Ects = 5 }],
    };

    [Fact]
    public async Task Load_ReadsTheStructure()
    {
        var (service, _, _) = Create(new ScriptedServer().OnJson($"GET api/studyprograms/{ProgramId}/structure", Structure(3)));

        var loaded = await service.LoadAsync(ProgramId);

        Assert.Equal(3, loaded!.Version);
        Assert.Equal("Course v3", Assert.Single(loaded.Courses).Name);
    }

    [Fact]
    public async Task Load_ReturnsNull_WhenTheProgrammeCannotBeRead()
    {
        var (service, _, _) = Create(new ScriptedServer());

        Assert.Null(await service.LoadAsync(ProgramId));
    }

    [Fact]
    public async Task ASavedEdit_SendsTheRequest_AndMakesTheNextCourseReadUseTheNewVersion()
    {
        var courseQueries = new List<string>();
        var server = new ScriptedServer()
            .OnJson("GET api/settings", new UserSettings { ActiveStudyProgramId = ProgramId })
            .OnJson("GET api/studyprograms", new[] { new StudyProgramSummaryDto { Id = ProgramId, Name = "Mine", Version = 3 } })
            .On("GET api/courses", request =>
            {
                courseQueries.Add(request.RequestUri!.Query);
                return Json(HttpStatusCode.OK, Array.Empty<CourseDto>());
            })
            .OnJson($"PUT api/studyprograms/{ProgramId}", Structure(4));
        var (service, state, _) = Create(server);
        await state.GetCoursesAsync(); // cached for v=3

        var result = await service.SaveAsync(ProgramId, Request(3));
        await state.GetCoursesAsync();

        Assert.Equal(StudyProgramSaveOutcome.Saved, result.Outcome);
        Assert.Equal(4, result.Structure!.Version);
        Assert.Equal(["?program=7&v=3", "?program=7&v=4"], courseQueries);
        Assert.Contains("\"version\":3", Assert.Single(server.Bodies));
    }

    [Fact]
    public async Task AStaleVersion_IsAConflict_WithTheCurrentStructure_AndTheAppStateIsLeftAlone()
    {
        var courseQueries = new List<string>();
        var server = new ScriptedServer()
            .OnJson("GET api/settings", new UserSettings { ActiveStudyProgramId = ProgramId })
            .OnJson("GET api/studyprograms", new[] { new StudyProgramSummaryDto { Id = ProgramId, Name = "Mine", Version = 3 } })
            .On("GET api/courses", request =>
            {
                courseQueries.Add(request.RequestUri!.Query);
                return Json(HttpStatusCode.OK, Array.Empty<CourseDto>());
            })
            .On($"PUT api/studyprograms/{ProgramId}", _ => Json(HttpStatusCode.Conflict, Structure(5)));
        var (service, state, _) = Create(server);
        await state.GetCoursesAsync();

        var result = await service.SaveAsync(ProgramId, Request(3));
        await state.GetCoursesAsync();

        Assert.Equal(StudyProgramSaveOutcome.Conflict, result.Outcome);
        Assert.Equal(5, result.Structure!.Version);
        Assert.Single(courseQueries); // nothing was written, so nothing is read again
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, StudyProgramSaveOutcome.Rejected)]
    [InlineData(HttpStatusCode.NotFound, StudyProgramSaveOutcome.Rejected)]
    [InlineData(HttpStatusCode.InternalServerError, StudyProgramSaveOutcome.Failed)]
    public async Task AnErrorAnswer_IsRejectedOrFailed(HttpStatusCode status, StudyProgramSaveOutcome expected)
    {
        var (service, _, _) = Create(new ScriptedServer().On($"PUT api/studyprograms/{ProgramId}", _ => new HttpResponseMessage(status)));

        Assert.Equal(expected, (await service.SaveAsync(ProgramId, Request(3))).Outcome);
    }

    [Fact]
    public async Task NoAnswer_IsFailed()
    {
        var (service, _, _) = Create(new ScriptedServer().On($"PUT api/studyprograms/{ProgramId}", _ => throw new HttpRequestException("offline")));

        Assert.Equal(StudyProgramSaveOutcome.Failed, (await service.SaveAsync(ProgramId, Request(3))).Outcome);
    }

    [Fact]
    public async Task Impact_ReadsTheCountsOfTheCourse()
    {
        var (service, _, _) = Create(new ScriptedServer().OnJson($"GET api/studyprograms/{ProgramId}/courses/100001/impact",
            new StudyProgramCourseImpactDto { CourseId = 100001, Sessions = 4, Total = 4 }));

        var impact = await service.GetImpactAsync(ProgramId, 100001);

        Assert.Equal(4, impact!.Sessions);
        Assert.Null(await Create(new ScriptedServer()).Service.GetImpactAsync(ProgramId, 100001));
    }

    [Theory]
    [InlineData("archive")]
    [InlineData("restore")]
    public async Task ArchiveAndRestore_PostToTheCourse_AndTellTheAppStateLikeASave(string action)
    {
        var courseQueries = new List<string>();
        var server = new ScriptedServer()
            .OnJson("GET api/settings", new UserSettings { ActiveStudyProgramId = ProgramId })
            .OnJson("GET api/studyprograms", new[] { new StudyProgramSummaryDto { Id = ProgramId, Name = "Mine", Version = 3 } })
            .On("GET api/courses", request =>
            {
                courseQueries.Add(request.RequestUri!.Query);
                return Json(HttpStatusCode.OK, Array.Empty<CourseDto>());
            })
            .OnJson($"POST api/studyprograms/{ProgramId}/courses/100001/{action}", Structure(4));
        var (service, state, _) = Create(server);
        await state.GetCoursesAsync();

        var result = action == "archive" ? await service.ArchiveAsync(ProgramId, 100001) : await service.RestoreAsync(ProgramId, 100001);
        await state.GetCoursesAsync();

        Assert.Equal(StudyProgramCourseActionOutcome.Done, result.Outcome);
        Assert.Equal(4, result.Structure!.Version);
        Assert.Equal(["?program=7&v=3", "?program=7&v=4"], courseQueries);
    }

    [Fact]
    public async Task Delete_RemovesTheCourse_AndReadsTheSettingsAgain()
    {
        var settingsReads = 0;
        var server = new ScriptedServer()
            .On("GET api/settings", _ =>
            {
                settingsReads++;
                return Json(HttpStatusCode.OK, new UserSettings());
            })
            .OnJson($"DELETE api/studyprograms/{ProgramId}/courses/100001", Structure(4));
        var (service, _, _) = Create(server);

        var result = await service.DeleteAsync(ProgramId, 100001);

        Assert.Equal(StudyProgramCourseActionOutcome.Done, result.Outcome);
        Assert.Equal(1, settingsReads); // the server dropped the course from the selected/completed lists
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, StudyProgramCourseActionOutcome.Rejected)]
    [InlineData(HttpStatusCode.NotFound, StudyProgramCourseActionOutcome.Rejected)]
    [InlineData(HttpStatusCode.InternalServerError, StudyProgramCourseActionOutcome.Failed)]
    public async Task AnErrorAnswer_OfACourseAction_IsRejectedOrFailed(HttpStatusCode status, StudyProgramCourseActionOutcome expected)
    {
        var (service, _, _) = Create(new ScriptedServer().On($"POST api/studyprograms/{ProgramId}/courses/100001/archive", _ => new HttpResponseMessage(status)));

        Assert.Equal(expected, (await service.ArchiveAsync(ProgramId, 100001)).Outcome);
    }

    [Fact]
    public async Task NoAnswer_OfACourseAction_IsFailed()
    {
        var (service, _, _) = Create(new ScriptedServer().On($"DELETE api/studyprograms/{ProgramId}/courses/100001", _ => throw new HttpRequestException("offline")));

        Assert.Equal(StudyProgramCourseActionOutcome.Failed, (await service.DeleteAsync(ProgramId, 100001)).Outcome);
    }
}
