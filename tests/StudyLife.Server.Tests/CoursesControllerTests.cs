// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Net;
using System.Net.Http.Json;
using StudyLife.Server.Services;
using StudyLife.Shared;

namespace StudyLife.Server.Tests;

/// <summary>
/// All tests share one factory/DB - that's unproblematic here because GET /api/courses is
/// purely read-only and the only mutation (POST /api/studyprograms) exclusively creates new
/// study programs uniquely named per test, instead of modifying existing state.
/// </summary>
public class CoursesControllerTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly HttpClient _client;

    public CoursesControllerTests(CustomWebApplicationFactory factory)
        => _client = factory.CreateClient();

    [Fact]
    public async Task GetAll_NoQueryParam_ReturnsTheActiveProgrammesCatalog()
    {
        // The seeded user's active programme is their copy of the former built-in programme.
        var response = await _client.GetAsync("/api/courses");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var courses = await response.Content.ReadFromJsonAsync<List<CourseDto>>();
        Assert.NotNull(courses);
        Assert.Equal(SeededProgramme.Courses.Count, courses!.Count);
        Assert.Contains(courses, c => c.Id == SeededProgramme.Id(1) && c.Name == "Artificial Intelligence");
        Assert.DoesNotContain(courses, c => c.Id <= StudyProgramCatalog.CustomCourseIdOffset);
    }

    [Fact]
    public async Task GetAll_ProgramZero_IsAnEmptyCatalog()
    {
        var response = await _client.GetAsync("/api/courses?program=0");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var courses = await response.Content.ReadFromJsonAsync<List<CourseDto>>();
        Assert.NotNull(courses);
        Assert.Empty(courses!);
        Assert.Null(response.Headers.CacheControl?.MaxAge);
    }

    [Theory]
    [InlineData(987654)]
    [InlineData(-5)]
    public async Task GetAll_UnknownProgramId_IsAnEmptyCatalog(int program)
    {
        // A stale or foreign id: an empty list (never another programme, never a 404 that
        // would break the client's offline cache), and no browser max-age.
        var response = await _client.GetAsync($"/api/courses?program={program}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var courses = await response.Content.ReadFromJsonAsync<List<CourseDto>>();
        Assert.NotNull(courses);
        Assert.Empty(courses!);
        Assert.Null(response.Headers.CacheControl?.MaxAge);
    }
    [Fact]
    public async Task GetAll_CustomProgramId_ReturnsOnlyItsOwnCoursesWithOffsetIds()
    {
        var createRequest = new CreateStudyProgramRequestDto
        {
            Name = $"Custom Program {Guid.NewGuid():N}",
            Groups = new List<CreateStudyProgramGroupDto>
            {
                new() { Name = "Wahlfach A", EctsQuota = 5 },
            },
            Courses = new List<CreateStudyProgramCourseDto>
            {
                new() { Semester = 1, Name = "Kurs Eins", Code = "K1", Ects = 5, Group = null, Topics = new List<string> { "Thema A", "Thema B" } },
                new() { Semester = 2, Name = "Kurs Zwei", Code = "K2", Ects = 7, Group = "Wahlfach A", Topics = new List<string>() },
            },
        };
        var createResponse = await _client.PostAsJsonAsync("/api/studyprograms", createRequest);
        Assert.Equal(HttpStatusCode.OK, createResponse.StatusCode);
        var created = await createResponse.Content.ReadFromJsonAsync<StudyProgramSummaryDto>();
        Assert.NotNull(created);

        var response = await _client.GetAsync($"/api/courses?program={created.Id}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var courses = await response.Content.ReadFromJsonAsync<List<CourseDto>>();
        Assert.NotNull(courses);
        Assert.Equal(2, courses!.Count);

        // Custom course ids are shifted by StudyProgramCatalog.CustomCourseIdOffset (100000)
        // to avoid colliding with the seeded programme (ids 100001 and up).
        Assert.All(courses, c => Assert.True(c.Id >= 100000));

        var kurs1 = courses.Single(c => c.Name == "Kurs Eins");
        Assert.Equal(5, kurs1.Ects);
        Assert.Null(kurs1.Group);
        Assert.Equal(new List<string> { "Thema A", "Thema B" }, kurs1.Topics);
        Assert.Equal(1, kurs1.Semester);

        var kurs2 = courses.Single(c => c.Name == "Kurs Zwei");
        Assert.Equal(7, kurs2.Ects);
        Assert.Equal("Wahlfach A", kurs2.Group);
        Assert.Equal(2, kurs2.Semester);
    }

    [Fact]
    public async Task GetAll_TwoDifferentCustomPrograms_AreIsolatedFromEachOther()
    {
        var programA = await CreateProgram($"Program A {Guid.NewGuid():N}", "Kurs A-1");
        var programB = await CreateProgram($"Program B {Guid.NewGuid():N}", "Kurs B-1");

        var coursesA = await (await _client.GetAsync($"/api/courses?program={programA.Id}"))
            .Content.ReadFromJsonAsync<List<CourseDto>>();
        var coursesB = await (await _client.GetAsync($"/api/courses?program={programB.Id}"))
            .Content.ReadFromJsonAsync<List<CourseDto>>();

        Assert.Single(coursesA!);
        Assert.Single(coursesB!);
        Assert.Equal("Kurs A-1", coursesA!.Single().Name);
        Assert.Equal("Kurs B-1", coursesB!.Single().Name);
        Assert.NotEqual(coursesA!.Single().Id, coursesB!.Single().Id);
    }

    private async Task<StudyProgramSummaryDto> CreateProgram(string name, string courseName)
    {
        var request = new CreateStudyProgramRequestDto
        {
            Name = name,
            Courses = new List<CreateStudyProgramCourseDto>
            {
                new() { Semester = 1, Name = courseName, Ects = 5 },
            },
        };
        var response = await _client.PostAsJsonAsync("/api/studyprograms", request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var dto = await response.Content.ReadFromJsonAsync<StudyProgramSummaryDto>();
        Assert.NotNull(dto);
        return dto!;
    }
}
