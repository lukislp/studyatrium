// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using StudyLife.Server.Data;
using StudyLife.Server.Services;
using StudyLife.Shared;

namespace StudyLife.Server.Tests;

/// <summary>
/// Importing a backup written before format 3, when the built-in programme still lived in code
/// and its courses had the shared ids 1-62: the import gives the account its own copy of that
/// programme (the same copy the startup upgrade makes) and maps every old id onto it. Every test
/// owns its factory: an import replaces all of the caller's data.
/// </summary>
public sealed class BackupImportLegacyBuiltInTests : IDisposable
{
    private readonly CustomWebApplicationFactory _factory = new();
    private readonly HttpClient _client;
    private static readonly DateTime Day = new(2026, 10, 1, 9, 0, 0);

    public BackupImportLegacyBuiltInTests() => _client = _factory.CreateClient();

    public void Dispose() => _factory.Dispose();

    private static StudyProgramTemplate Template => StudyProgramTemplates.AppliedAi;

    private async Task<BackupImportResponseDto> ImportAsync(BackupExportDto file)
    {
        var response = await _client.PostAsJsonAsync("/api/backup/import-json", file);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<BackupImportResponseDto>())!;
    }

    /// <summary>A format-2 file of somebody who studied on the built-in programme.</summary>
    private static BackupExportDto OldFileOnTheBuiltInProgramme() => new()
    {
        FormatVersion = 2,
        ExportedAt = Day,
        Sessions = new List<StudySessionDto>
        {
            new() { Id = 1, CourseId = 1, CourseName = "Artificial Intelligence", CourseColor = "#101010", StartTime = Day, EndTime = Day.AddHours(2), IsCompleted = true, TimerModeId = 1 },
            // Former id 23 is not part of the template any more.
            new() { Id = 2, CourseId = 23, CourseName = "Retired course", CourseColor = "#202020", StartTime = Day.AddDays(1), EndTime = Day.AddDays(1).AddHours(1), IsCompleted = true, TimerModeId = 1 },
        },
        Notes = new List<NoteDto>
        {
            new() { Id = 1, Title = "On course 3", Content = "x", CourseId = 3, SessionId = 1, CreatedAt = Day, UpdatedAt = Day },
        },
        CourseGoals = new List<CourseGoalDto>
        {
            new() { CourseId = 2, CourseName = "Course 2", Grade = 1.3m, CompletedTopics = "Topic A,Topic B", CompletedAt = Day },
        },
        SessionTemplates = new List<SessionTemplateDto>
        {
            new() { Name = "Weekly", CourseId = 4, CourseName = "Course 4", DurationMinutes = 90, CreatedAt = Day },
        },
        CourseResources = new List<CourseResourceDto>
        {
            new() { CourseId = 5, Title = "Script", Url = "https://example.com/script", CreatedAt = Day },
        },
        Settings = new UserSettingsDto { SelectedCourseIds = new List<int> { 1, 2 }, CompletedCourseIds = new List<int> { 3 }, ActiveStudyProgramId = null },
    };

    [Fact]
    public async Task OldFileOnTheBuiltInProgramme_GetsItsOwnCopy_AndEveryOldIdIsMappedOntoIt()
    {
        var result = await ImportAsync(OldFileOnTheBuiltInProgramme());

        Assert.Equal(1, result.Imported["legacyBuiltInProgramme"]);
        Assert.Equal(2, result.Imported["sessions"]);
        Assert.Equal(1, result.Imported["courseGoals"]);
        Assert.All(result.Dropped.Values, count => Assert.Equal(0, count));

        await _factory.WithDbAsync(async db =>
        {
            var copy = await db.StudyPrograms.SingleAsync();
            Assert.Equal(Template.Name, copy.Name);
            var courses = await db.CustomCourses.Where(c => c.StudyProgramId == copy.Id).ToListAsync();
            Assert.Equal(Template.Courses.Count + 1, courses.Count); // + the archived one for id 23
            int IdOf(int legacyId) => StudyProgramCatalog.ToPublicId(
                courses.Single(c => c.Name == Template.Courses.Single(t => t.LegacyId == legacyId).Name).Id);
            var retired = Assert.Single(courses, c => c.ArchivedAt != null);
            Assert.Equal("Retired course", retired.Name);

            var sessions = await db.Sessions.OrderBy(s => s.StartTime).ToListAsync();
            Assert.Equal(IdOf(1), sessions[0].CourseId);
            Assert.Equal(StudyProgramCatalog.ToPublicId(retired.Id), sessions[1].CourseId);
            Assert.Equal(IdOf(3), (await db.Notes.SingleAsync()).CourseId);
            var goal = await db.CourseGoals.SingleAsync();
            Assert.Equal(IdOf(2), goal.CourseId);
            Assert.Equal(1.3m, goal.Grade);
            Assert.Equal("Topic A,Topic B", goal.CompletedTopics);
            Assert.Equal(IdOf(4), (await db.SessionTemplates.SingleAsync()).CourseId);
            Assert.Equal(IdOf(5), (await db.CourseResources.SingleAsync()).CourseId);

            // Null active programme meant the built-in one: now the copy.
            var settings = await db.Settings.SingleAsync();
            Assert.Equal(copy.Id, settings.ActiveStudyProgramId);
            Assert.Equal(new[] { IdOf(1), IdOf(2) }, CommaSeparatedIds.Parse(settings.SelectedCourseIds));
            Assert.Equal(new[] { IdOf(3) }, CommaSeparatedIds.Parse(settings.CompletedCourseIds));

            Assert.Equal(0, await BuiltInProgrammeUpgrade.CountLegacyReferencesAsync(db, 1));
            return 0;
        });
    }

    [Fact]
    public async Task OldFileWithAnOwnActiveProgrammeAndOnlyTheDefaultSelection_GetsNoCopy()
    {
        // What older servers exported for a user who had hidden the built-in programme: the
        // default selection 1-4 was written although nothing used it.
        var file = new BackupExportDto
        {
            FormatVersion = 2,
            ExportedAt = Day,
            StudyPrograms = new List<StudyProgramExportDto> { new() { Id = 11, Name = "Own", CreatedAt = Day } },
            CustomCourses = new List<CustomCourseExportDto> { new() { Id = 21, StudyProgramId = 11, Semester = 1, Name = "Own course", Ects = 5 } },
            Settings = new UserSettingsDto
            {
                SelectedCourseIds = new List<int> { 1, 2, 3, 4, StudyProgramCatalog.CustomCourseIdOffset + 21 },
                CompletedCourseIds = new List<int>(),
                ActiveStudyProgramId = 11,
            },
        };

        var result = await ImportAsync(file);

        Assert.False(result.Imported.ContainsKey("legacyBuiltInProgramme"));
        Assert.Equal(4, result.Dropped["settingsSelectedCourseIds"]);
        await _factory.WithDbAsync(async db =>
        {
            var own = await db.StudyPrograms.SingleAsync();
            Assert.Equal("Own", own.Name);
            var settings = await db.Settings.SingleAsync();
            Assert.Equal(own.Id, settings.ActiveStudyProgramId);
            var ownCourse = StudyProgramCatalog.ToPublicId(await db.CustomCourses.Select(c => c.Id).SingleAsync());
            Assert.Equal(new[] { ownCourse }, CommaSeparatedIds.Parse(settings.SelectedCourseIds));
            return 0;
        });
    }

    [Fact]
    public async Task CurrentFormatFile_IsNeverMappedOntoACopy_AnOldIdThereIsDangling()
    {
        var file = OldFileOnTheBuiltInProgramme();
        file.FormatVersion = BackupDataService.CurrentFormatVersion;

        var result = await ImportAsync(file);

        Assert.False(result.Imported.ContainsKey("legacyBuiltInProgramme"));
        Assert.Equal(2, result.Dropped["sessions"]);
        await _factory.WithDbAsync(async db =>
        {
            Assert.Empty(await db.StudyPrograms.ToListAsync());
            Assert.Null((await db.Settings.SingleAsync()).ActiveStudyProgramId);
            Assert.Equal(0, await BuiltInProgrammeUpgrade.CountLegacyReferencesAsync(db, 1));
            return 0;
        });
    }

    [Fact]
    public async Task ExportOfTheCopy_RoundTripsAsAnOrdinaryProgramme()
    {
        await ImportAsync(OldFileOnTheBuiltInProgramme());
        var export = await _client.GetFromJsonAsync<BackupExportDto>("/api/backup/export");
        Assert.Equal(BackupDataService.CurrentFormatVersion, export!.FormatVersion);
        Assert.DoesNotContain(export.Sessions, s => LegacyBuiltInProgramme.IsLegacyId(s.CourseId));

        var result = await ImportAsync(export);

        Assert.False(result.Imported.ContainsKey("legacyBuiltInProgramme"));
        Assert.All(result.Dropped.Values, count => Assert.Equal(0, count));
        await _factory.WithDbAsync(async db =>
        {
            Assert.Equal(1, await db.StudyPrograms.CountAsync());
            Assert.Equal(2, await db.Sessions.CountAsync());
            return 0;
        });
    }
}
