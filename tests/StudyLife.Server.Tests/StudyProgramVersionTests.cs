// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.EntityFrameworkCore;
using StudyLife.Server.Services;
using StudyLife.Shared;

namespace StudyLife.Server.Tests;

/// <summary>
/// The structure version of a custom programme: reported on the summary and detail endpoints, the
/// key of the course-list cache, and carried through backup export/import (tolerating files that
/// predate it). Own class (own factory/DB) because the backup tests replace the user's data.
/// </summary>
public class StudyProgramVersionTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory;
    private readonly HttpClient _client;

    public StudyProgramVersionTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    private async Task<StudyProgramSummaryDto> CreateProgramAsync(string courseName = "Kurs Eins")
    {
        var response = await _client.PostAsJsonAsync("/api/studyprograms", new CreateStudyProgramRequestDto
        {
            Name = $"Versioned {Guid.NewGuid():N}",
            Courses = new List<CreateStudyProgramCourseDto> { new() { Semester = 1, Name = courseName, Ects = 5 } },
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<StudyProgramSummaryDto>())!;
    }

    private Task SetVersionAsync(int programId, int version) => _factory.WithDbAsync(async db =>
    {
        var program = await db.StudyPrograms.SingleAsync(p => p.Id == programId);
        program.Version = version;
        await db.SaveChangesAsync();
    });

    [Fact]
    public async Task NewProgram_StartsAtVersionZero_OnEveryEndpointThatReportsIt()
    {
        var created = await CreateProgramAsync();
        Assert.Equal(0, created.Version);

        var list = await _client.GetFromJsonAsync<List<StudyProgramSummaryDto>>("/api/studyprograms");
        Assert.Equal(0, list!.Single(p => p.Id == created.Id).Version);

        var detail = await _client.GetFromJsonAsync<StudyProgramDetailDto>($"/api/studyprograms/{created.Id}");
        Assert.Equal(0, detail!.Version);
    }

    [Fact]
    public async Task StoredVersion_IsReportedOnSummaryAndDetail_AndSurvivesTheCompletedToggle()
    {
        var created = await CreateProgramAsync();
        await SetVersionAsync(created.Id, 4);

        var list = await _client.GetFromJsonAsync<List<StudyProgramSummaryDto>>("/api/studyprograms");
        Assert.Equal(4, list!.Single(p => p.Id == created.Id).Version);
        var detail = await _client.GetFromJsonAsync<StudyProgramDetailDto>($"/api/studyprograms/{created.Id}");
        Assert.Equal(4, detail!.Version);

        var completed = await _client.PutAsJsonAsync($"/api/studyprograms/{created.Id}/completed",
            new SetStudyProgramCompletedDto { IsCompleted = true });
        var summary = await completed.Content.ReadFromJsonAsync<StudyProgramSummaryDto>();
        Assert.Equal(4, summary!.Version); // the completion flag is not a structure change
    }

    [Fact]
    public async Task NoProgrammeIsReportedAsBuiltIn_TheFormerOneIsAnOrdinaryCopy()
    {
        var list = await _client.GetFromJsonAsync<List<StudyProgramSummaryDto>>("/api/studyprograms");
        Assert.NotEmpty(list!);
        Assert.All(list!, p => Assert.False(p.IsBuiltIn));
    }

    [Fact]
    public async Task CourseListCache_IsKeyedByVersion_SoABumpShowsTheNewStructure()
    {
        var created = await CreateProgramAsync("Before");
        var url = $"/api/courses?program={created.Id}";
        Assert.Equal("Before", Assert.Single((await _client.GetFromJsonAsync<List<CourseDto>>(url))!).Name);

        // A structure change behind the cache's back is not seen while the version stays...
        await _factory.WithDbAsync(async db =>
        {
            var course = await db.CustomCourses.SingleAsync(c => c.StudyProgramId == created.Id);
            course.Name = "After";
            await db.SaveChangesAsync();
        });
        Assert.Equal("Before", Assert.Single((await _client.GetFromJsonAsync<List<CourseDto>>(url))!).Name);

        // ...and is seen as soon as the version moves, whatever the client sends as v.
        await SetVersionAsync(created.Id, 1);
        Assert.Equal("After", Assert.Single((await _client.GetFromJsonAsync<List<CourseDto>>(url))!).Name);
        Assert.Equal("After", Assert.Single((await _client.GetFromJsonAsync<List<CourseDto>>(url + "&v=1"))!).Name);
    }

    [Fact]
    public async Task Backup_RoundTrip_KeepsVersionAndArchivedAt()
    {
        var created = await CreateProgramAsync();
        var archivedAt = new DateTime(2026, 11, 20, 8, 30, 0, DateTimeKind.Utc);
        await _factory.WithDbAsync(async db =>
        {
            (await db.StudyPrograms.SingleAsync(p => p.Id == created.Id)).Version = 3;
            (await db.CustomCourses.SingleAsync(c => c.StudyProgramId == created.Id)).ArchivedAt = archivedAt;
            await db.SaveChangesAsync();
        });

        var export = await _client.GetFromJsonAsync<BackupExportDto>("/api/backup/export");
        Assert.Equal(3, export!.StudyPrograms.Single(p => p.Id == created.Id).Version);
        Assert.Equal(archivedAt, export.CustomCourses.Single(c => c.StudyProgramId == created.Id).ArchivedAt);

        var import = await _client.PostAsJsonAsync("/api/backup/import-json", export);
        Assert.Equal(HttpStatusCode.OK, import.StatusCode);

        await _factory.WithDbAsync(async db =>
        {
            var program = await db.StudyPrograms.SingleAsync(p => p.Name == created.Name);
            Assert.Equal(3, program.Version);
            var course = await db.CustomCourses.SingleAsync(c => c.StudyProgramId == program.Id);
            Assert.Equal(archivedAt, course.ArchivedAt);
        });
    }

    [Fact]
    public async Task Backup_ImportOfAFileWithoutTheNewFields_ReadsVersionZeroAndNoArchive()
    {
        var name = $"OldFile-{Guid.NewGuid():N}";
        var oldJson = $$"""
        {
          "formatVersion": 2,
          "exportedAt": "2026-10-01T00:00:00Z",
          "sessions": [], "notes": [], "courseGoals": [], "courseResources": [], "sessionTemplates": [],
          "settings": { "selectedCourseIds": [], "completedCourseIds": [], "theme": "dark" },
          "studyPrograms": [{ "id": 11, "name": "{{name}}", "createdAt": "2026-09-01T00:00:00Z", "isCompleted": false }],
          "courseGroups": [],
          "customCourses": [{ "id": 21, "studyProgramId": 11, "semester": 1, "name": "Old course", "code": "", "color": "#6C5CE7", "icon": "x", "ects": 5, "courseGroupId": null, "topics": "" }]
        }
        """;

        using var content = new StringContent(oldJson, Encoding.UTF8, "application/json");
        var response = await _client.PostAsync("/api/backup/import-json", content);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        await _factory.WithDbAsync(async db =>
        {
            var program = await db.StudyPrograms.SingleAsync(p => p.Name == name);
            Assert.Equal(0, program.Version);
            Assert.Null((await db.CustomCourses.SingleAsync(c => c.StudyProgramId == program.Id)).ArchivedAt);
        });
        var list = await _client.GetFromJsonAsync<List<StudyProgramSummaryDto>>("/api/studyprograms");
        Assert.Equal(0, list!.Single(p => p.Name == name).Version);
    }
}
