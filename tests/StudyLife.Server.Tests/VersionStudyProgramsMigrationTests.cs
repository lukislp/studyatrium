// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using StudyLife.Server.Data;

namespace StudyLife.Server.Tests;

/// <summary>
/// The migration that adds StudyPrograms.Version and CustomCourses.ArchivedAt, on a real SQLite
/// file at the schema before it: existing programmes and courses keep their rows and read as
/// version 0 / not archived.
/// </summary>
public class VersionStudyProgramsMigrationTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"studylife-verprog-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        using (var poolProbe = new SqliteConnection($"Data Source={_dbPath}"))
            SqliteConnection.ClearPool(poolProbe);
        foreach (var f in new[] { _dbPath, _dbPath + "-wal", _dbPath + "-shm" })
        {
            try { File.Delete(f); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task ExistingProgrammesAndCourses_KeepTheirRows_WithVersionZeroAndNoArchive()
    {
        var options = new DbContextOptionsBuilder<StudyLifeDb>().UseSqlite($"Data Source={_dbPath}").Options;
        using var db = new StudyLifeDb(options, new TestCurrentUserAccessor());
        var migrator = db.GetInfrastructure().GetRequiredService<IMigrator>();
        await migrator.MigrateAsync("RemoveApnsPushSubscriptions"); // the schema before this change
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO "StudyPrograms" ("AuthUserId", "Name", "CreatedAt", "IsCompleted")
            VALUES (1, 'Old programme', '2026-09-01 10:00:00', 1)
            """);
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO "CustomCourses" ("AuthUserId", "StudyProgramId", "Semester", "Name", "Code", "Color", "Icon", "Ects", "Topics")
            VALUES (1, 1, 2, 'Old course', 'OC', '#6C5CE7', 'x', 6, 'a,b')
            """);

        await db.Database.MigrateAsync();

        var program = Assert.Single(await db.StudyPrograms.IgnoreQueryFilters().AsNoTracking().ToListAsync());
        Assert.Equal("Old programme", program.Name);
        Assert.True(program.IsCompleted);
        Assert.Equal(0, program.Version);
        var course = Assert.Single(await db.CustomCourses.IgnoreQueryFilters().AsNoTracking().ToListAsync());
        Assert.Equal("Old course", course.Name);
        Assert.Equal(6, course.Ects);
        Assert.Null(course.ArchivedAt);
    }
}
