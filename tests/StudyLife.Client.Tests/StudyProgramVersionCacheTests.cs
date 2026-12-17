// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Net;
using System.Net.Http.Json;
using StudyLife.Client.Models;
using StudyLife.Shared;

namespace StudyLife.Client.Tests;

/// <summary>
/// A custom programme's course list and group quotas are cached per programme AND structure
/// version: the course URL carries ?v=, and a newer version seen in the programme list (or the
/// detail) makes the next read go to the server again instead of serving the old structure.
/// </summary>
public class StudyProgramVersionCacheTests
{
    private const int ProgramId = 7;

    private sealed class Script
    {
        public int ProgramVersion { get; set; } = 3;
        public List<string> CourseQueries { get; } = [];
        public int DetailFetches { get; set; }
        public ScriptedServer Server { get; }

        public Script()
        {
            Server = new ScriptedServer()
                .OnJson("GET api/settings", new UserSettings { ActiveStudyProgramId = ProgramId })
                .On("GET api/studyprograms", _ => Json(new[]
                {
                    new StudyProgramSummaryDto { Id = ProgramId, Name = "Mine", Version = ProgramVersion },
                }))
                .On("GET api/courses", request =>
                {
                    CourseQueries.Add(request.RequestUri!.Query);
                    return Json(new[] { new CourseDto { Id = 100001, Name = $"Course v{ProgramVersion}", Ects = 5 } });
                })
                .On($"GET api/studyprograms/{ProgramId}", _ =>
                {
                    DetailFetches++;
                    return Json(new StudyProgramDetailDto
                    {
                        Id = ProgramId,
                        Name = "Mine",
                        Version = ProgramVersion,
                        GroupEctsQuotas = new Dictionary<string, int> { ["Wahl"] = 10 },
                    });
                });
        }

        private static HttpResponseMessage Json(object body) => new(HttpStatusCode.OK) { Content = JsonContent.Create(body) };
    }

    [Fact]
    public async Task TheCourseUrl_CarriesTheProgrammesVersion_AndTheListIsReadOnlyOnce()
    {
        var script = new Script();
        var state = AiConsentFixtures.NewAppState(script.Server);

        var first = await state.GetCoursesAsync();
        var second = await state.GetCoursesAsync();

        Assert.Equal("Course v3", Assert.Single(first).Name);
        Assert.Same(first, second);
        Assert.Equal(["?program=7&v=3"], script.CourseQueries);
        Assert.Equal(1, script.Server.Count("GET api/studyprograms")); // only to learn the version
    }

    [Fact]
    public async Task ANewerVersionInTheProgrammeList_DropsTheCachedCourses()
    {
        var script = new Script();
        var state = AiConsentFixtures.NewAppState(script.Server);
        await state.GetCoursesAsync();

        script.ProgramVersion = 4; // an edit on another device, seen on the next programme list read
        await state.GetStudyProgramsAsync();
        var courses = await state.GetCoursesAsync();

        Assert.Equal("Course v4", Assert.Single(courses).Name);
        Assert.Equal(["?program=7&v=3", "?program=7&v=4"], script.CourseQueries);
    }

    [Fact]
    public async Task ObservingTheSameVersionAgain_KeepsTheCache()
    {
        var script = new Script();
        var state = AiConsentFixtures.NewAppState(script.Server);
        await state.GetCoursesAsync();

        state.ObserveStudyPrograms([new StudyProgramSummaryDto { Id = ProgramId, Version = 3 }]);
        await state.GetCoursesAsync();

        Assert.Single(script.CourseQueries);
    }

    [Fact]
    public async Task TheGroupQuotas_AreRefetchedWhenTheVersionMoves_NotBefore()
    {
        var script = new Script();
        var state = AiConsentFixtures.NewAppState(script.Server);

        var quotas = await state.GetActiveGroupQuotasAsync();
        await state.GetActiveGroupQuotasAsync();
        Assert.Equal(10, quotas["Wahl"]);
        Assert.Equal(1, script.DetailFetches);

        script.ProgramVersion = 4;
        await state.GetStudyProgramsAsync();
        await state.GetActiveGroupQuotasAsync();
        Assert.Equal(2, script.DetailFetches);
    }

    [Fact]
    public async Task WithNoActiveProgramme_TheCatalogIsEmpty_WithoutAnyRequest()
    {
        var script = new Script();
        script.Server.OnJson("GET api/settings", new UserSettings { ActiveStudyProgramId = null });
        var state = AiConsentFixtures.NewAppState(script.Server);

        var courses = await state.GetCoursesAsync();
        var quotas = await state.GetActiveGroupQuotasAsync();

        Assert.Empty(courses);
        Assert.Empty(quotas);
        Assert.Empty(script.CourseQueries);
        Assert.Equal(0, script.Server.Count("GET api/studyprograms"));
        Assert.Equal(0, script.DetailFetches);
    }
}
