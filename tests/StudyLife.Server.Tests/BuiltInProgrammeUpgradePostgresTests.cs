// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using StudyLife.Server.Data;
using StudyLife.Server.Services;
using StudyLife.Shared;

namespace StudyLife.Server.Tests;

/// <summary>
/// A fact that runs only against a real Postgres server: the connection string (a role that may
/// create databases) comes from STUDYLIFE_TEST_POSTGRES. The test-postgres job of the CI/CD
/// workflow starts a Postgres service container and sets it; everywhere else the test is skipped.
/// </summary>
public sealed class PostgresFactAttribute : FactAttribute
{
    public const string ConnectionStringVariable = "STUDYLIFE_TEST_POSTGRES";

    public PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ConnectionStringVariable)))
            Skip = $"needs a Postgres server ({ConnectionStringVariable})";
    }
}

/// <summary>
/// The one-time upgrade of the former built-in programme on a REAL Postgres database (the
/// production database), the way it runs on the first start of the release: every Postgres
/// migration applied to an empty database, then users with pre-upgrade data in every place a
/// course id can live, then <see cref="BuiltInProgrammeUpgrade.RunAsync"/>. The SQLite tests
/// (BuiltInProgrammeUpgradeTests) cover the same rules; these prove the SQL, the transactions and
/// the row lock behave the same on Postgres. Every test gets its own database.
/// </summary>
[Trait("Category", "Postgres")]
public sealed class BuiltInProgrammeUpgradePostgresTests : IAsyncLifetime
{
    private static readonly DateTime Now = new(2026, 12, 17, 9, 0, 0);
    private static StudyProgramTemplate Template => StudyProgramTemplates.AppliedAi;

    private string _adminConnectionString = "";
    private string _connectionString = "";
    private string _database = "";

    public async Task InitializeAsync()
    {
        _adminConnectionString = Environment.GetEnvironmentVariable(PostgresFactAttribute.ConnectionStringVariable) ?? "";
        if (string.IsNullOrWhiteSpace(_adminConnectionString)) return; // skipped
        _database = "upgrade_" + Guid.NewGuid().ToString("N")[..12];
        await ExecuteAdminAsync($"CREATE DATABASE \"{_database}\"");
        _connectionString = new NpgsqlConnectionStringBuilder(_adminConnectionString) { Database = _database }.ConnectionString;
        await using var db = NewContext();
        await db.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        if (_database.Length == 0) return;
        NpgsqlConnection.ClearAllPools();
        await ExecuteAdminAsync($"DROP DATABASE IF EXISTS \"{_database}\" WITH (FORCE)");
    }

    private async Task ExecuteAdminAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(_adminConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    // No current user (0): nothing is stamped, every row carries its AuthUserId explicitly, the
    // way the upgrade itself works (IgnoreQueryFilters + explicit AuthUserId).
    private StudyLifeDbPostgres NewContext() =>
        new(new DbContextOptionsBuilder<StudyLifeDbPostgres>().UseNpgsql(_connectionString).Options,
            new TestCurrentUserAccessor { AuthUserId = 0 });

    private async Task<T> WithDbAsync<T>(Func<StudyLifeDb, Task<T>> work)
    {
        await using var db = NewContext();
        return await work(db);
    }

    private async Task<BuiltInProgrammeUpgradeResult> RunAsync(Func<StudyLifeDb, int, Task>? afterRewrite = null)
    {
        await using var db = NewContext();
        var counter = new InMemoryVersionCounter();
        var upgrade = new BuiltInProgrammeUpgrade(db, new SettingsCacheVersion(counter), new SessionHistoryCacheVersion(counter),
            NullLogger<BuiltInProgrammeUpgrade>.Instance)
        {
            AfterRewriteForTests = afterRewrite,
        };
        return await upgrade.RunAsync();
    }

    // ── Pre-upgrade data ─────────────────────────────────────────────────────────────────────

    private sealed record Users(int ActiveBuiltIn, int NoSettingsRow, int OwnActiveProgramme, int OwnProgramme,
        int DismissedWithoutData, int DismissedWithData);

    private static async Task<int> AddUserAsync(StudyLifeDb db, string name)
    {
        var user = new AuthUserEntity { DisplayName = name, CreatedAt = Now };
        db.AuthUsers.Add(user);
        await db.SaveChangesAsync();
        return user.Id;
    }

    /// <summary>Sessions, notes, a graded goal with completed topics, a template, a resource,
    /// course-keyed reminder keys and a timer, all on old ids of one user.</summary>
    private static void AddLegacyData(StudyLifeDb db, int userId, int firstSessionCourse = 1)
    {
        db.Sessions.AddRange(
            new StudySessionEntity
            {
                AuthUserId = userId,
                CourseId = firstSessionCourse,
                CourseName = "Alt-Kurs",
                CourseColor = "#112233",
                StartTime = Now.AddDays(-3),
                EndTime = Now.AddDays(-3).AddHours(2),
                IsCompleted = true,
                TimerModeId = 1,
            },
            new StudySessionEntity
            {
                AuthUserId = userId,
                CourseId = 5,
                CourseName = "Kurs 5",
                CourseColor = "#445566",
                StartTime = Now.AddDays(2),
                EndTime = Now.AddDays(2).AddHours(1),
                TimerModeId = 1,
            });
        db.Notes.AddRange(
            new NoteEntity { AuthUserId = userId, Title = "on 3", Content = "x", CourseId = 3, CreatedAt = Now, UpdatedAt = Now },
            new NoteEntity { AuthUserId = userId, Title = "no course", Content = "x", CreatedAt = Now, UpdatedAt = Now });
        db.CourseGoals.Add(new CourseGoalEntity
        {
            AuthUserId = userId,
            CourseId = 2,
            CourseName = "Kurs 2",
            Grade = 1.7m,
            CompletedTopics = "Topic A,Topic B",
            Tag = "exam",
            CompletedAt = Now.AddDays(-30),
            TargetDate = Now.AddDays(-31),
            CompletionNote = "done",
        });
        db.SessionTemplates.Add(new SessionTemplateEntity
        {
            AuthUserId = userId,
            Name = "Weekly",
            CourseId = 4,
            CourseName = "Kurs 4",
            CourseColor = "#778899",
            DurationMinutes = 90,
            CreatedAt = Now,
        });
        db.CourseResources.Add(new CourseResourceEntity { AuthUserId = userId, CourseId = 5, Title = "Script", Url = "https://example.com/s", CreatedAt = Now });
        db.SentReminders.AddRange(
            new SentReminderEntity { AuthUserId = userId, Key = "coursegoal:2:reminder0d", SentAt = Now },
            new SentReminderEntity { AuthUserId = userId, Key = "courseinactivity:5:2026-12-01", SentAt = Now },
            new SentReminderEntity { AuthUserId = userId, Key = "coursealmostdone:4:2026-W50", SentAt = Now },
            new SentReminderEntity { AuthUserId = userId, Key = "weeklygoalnudge:2026-W50", SentAt = Now });
        db.TimerState.Add(new TimerStateEntity { AuthUserId = userId, IsRunning = true, CurrentRound = 2, TimerModeId = 1, UpdatedAt = Now });
    }

    private Task<Users> SeedAsync() => WithDbAsync(async db =>
    {
        // Used the built-in programme as the active one (no programme row was active then).
        var activeBuiltIn = await AddUserAsync(db, "active-built-in");
        db.Settings.Add(new UserSettingsEntity
        {
            AuthUserId = activeBuiltIn,
            LegacyBuiltInProgramDismissed = false,
            ActiveStudyProgramId = null,
            SelectedCourseIds = "1,2,7",
            CompletedCourseIds = "3,23",
        });
        AddLegacyData(db, activeBuiltIn);

        // Never saved settings: the built-in programme was their default.
        var noSettings = await AddUserAsync(db, "no-settings-row");
        AddLegacyData(db, noSettings);

        // An own programme is active; the built-in one was still shown and is in the lists.
        var ownActive = await AddUserAsync(db, "own-active-programme");
        var own = await StudyProgramWriter.InsertAsync(db, ownActive, new CreateStudyProgramRequestDto
        {
            Name = "Own",
            Courses = new List<CreateStudyProgramCourseDto> { new() { Semester = 1, Name = "Own course", Ects = 5 } },
        }, Now.AddDays(-100));
        var ownCourse = StudyProgramCatalog.ToPublicId(own.Courses.Single().Id);
        db.Settings.Add(new UserSettingsEntity
        {
            AuthUserId = ownActive,
            LegacyBuiltInProgramDismissed = false,
            ActiveStudyProgramId = own.Program.Id,
            SelectedCourseIds = $"1,{ownCourse}",
            CompletedCourseIds = "",
        });

        // Hid it, nothing on it.
        var dismissedWithout = await AddUserAsync(db, "dismissed-without-data");
        db.Settings.Add(new UserSettingsEntity
        {
            AuthUserId = dismissedWithout,
            LegacyBuiltInProgramDismissed = true,
            ActiveStudyProgramId = null,
            SelectedCourseIds = "",
            CompletedCourseIds = "",
        });

        // Hid it but still has data on it, first session on 23 (not in the template).
        var dismissedWith = await AddUserAsync(db, "dismissed-with-data");
        db.Settings.Add(new UserSettingsEntity
        {
            AuthUserId = dismissedWith,
            LegacyBuiltInProgramDismissed = true,
            ActiveStudyProgramId = null,
            SelectedCourseIds = "",
            CompletedCourseIds = "",
        });
        AddLegacyData(db, dismissedWith, firstSessionCourse: 23);

        await db.SaveChangesAsync();
        return new Users(activeBuiltIn, noSettings, ownActive, own.Program.Id, dismissedWithout, dismissedWith);
    });

    private static IQueryable<StudyProgramEntity> Programmes(StudyLifeDb db, int userId) =>
        db.StudyPrograms.IgnoreQueryFilters().AsNoTracking().Where(p => p.AuthUserId == userId);

    private static async Task<int> CopyCourseIdAsync(StudyLifeDb db, int userId, int legacyId)
    {
        var name = Template.Courses.Single(c => c.LegacyId == legacyId).Name;
        var copy = await Programmes(db, userId).SingleAsync(p => p.Name == Template.Name);
        var id = await db.CustomCourses.IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.StudyProgramId == copy.Id && c.Name == name).Select(c => c.Id).SingleAsync();
        return StudyProgramCatalog.ToPublicId(id);
    }

    private static async Task<List<int>> CopyCourseIdsAsync(StudyLifeDb db, int userId, params int[] legacyIds)
    {
        var ids = new List<int>();
        foreach (var legacyId in legacyIds) ids.Add(await CopyCourseIdAsync(db, userId, legacyId));
        return ids;
    }

    private static async Task<int> AllLegacyReferencesAsync(StudyLifeDb db)
    {
        var total = 0;
        foreach (var userId in await db.AuthUsers.AsNoTracking().Select(u => u.Id).ToListAsync())
            total += await BuiltInProgrammeUpgrade.CountLegacyReferencesAsync(db, userId);
        return total;
    }

    private static async Task AssertDataRewrittenAsync(StudyLifeDb db, int u, int firstSessionCourse)
    {
        Assert.Equal(0, await BuiltInProgrammeUpgrade.CountLegacyReferencesAsync(db, u));
        var sessions = await db.Sessions.IgnoreQueryFilters().AsNoTracking().Where(s => s.AuthUserId == u).OrderBy(s => s.StartTime).ToListAsync();
        Assert.Equal(firstSessionCourse, sessions[0].CourseId);
        Assert.Equal("Alt-Kurs", sessions[0].CourseName);
        Assert.Equal("#112233", sessions[0].CourseColor);
        Assert.True(sessions[0].IsCompleted);
        Assert.Equal(await CopyCourseIdAsync(db, u, 5), sessions[1].CourseId);

        var notes = await db.Notes.IgnoreQueryFilters().AsNoTracking().Where(n => n.AuthUserId == u).ToListAsync();
        Assert.Equal(await CopyCourseIdAsync(db, u, 3), notes.Single(n => n.Title == "on 3").CourseId);
        Assert.Null(notes.Single(n => n.Title == "no course").CourseId);

        var goal = await db.CourseGoals.IgnoreQueryFilters().AsNoTracking().SingleAsync(g => g.AuthUserId == u);
        Assert.Equal(await CopyCourseIdAsync(db, u, 2), goal.CourseId);
        Assert.Equal(1.7m, goal.Grade);
        Assert.Equal("Topic A,Topic B", goal.CompletedTopics);
        Assert.Equal("done", goal.CompletionNote);

        var template = await db.SessionTemplates.IgnoreQueryFilters().AsNoTracking().SingleAsync(t => t.AuthUserId == u);
        Assert.Equal(await CopyCourseIdAsync(db, u, 4), template.CourseId);
        var resource = await db.CourseResources.IgnoreQueryFilters().AsNoTracking().SingleAsync(r => r.AuthUserId == u);
        Assert.Equal(await CopyCourseIdAsync(db, u, 5), resource.CourseId);

        var keys = await db.SentReminders.IgnoreQueryFilters().AsNoTracking().Where(r => r.AuthUserId == u).Select(r => r.Key).ToListAsync();
        Assert.Contains($"coursegoal:{await CopyCourseIdAsync(db, u, 2)}:reminder0d", keys);
        Assert.Contains($"courseinactivity:{await CopyCourseIdAsync(db, u, 5)}:2026-12-01", keys);
        Assert.Contains($"coursealmostdone:{await CopyCourseIdAsync(db, u, 4)}:2026-W50", keys);
        Assert.Contains("weeklygoalnudge:2026-W50", keys);

        var timer = await db.TimerState.IgnoreQueryFilters().AsNoTracking().SingleAsync(t => t.AuthUserId == u);
        Assert.True(timer.IsRunning);
        Assert.Equal(2, timer.CurrentRound);
    }

    // ── Tests ────────────────────────────────────────────────────────────────────────────────

    [PostgresFact]
    public async Task Upgrade_OnPostgres_CopiesRewritesVerifies_AndASecondRunIsANoOp()
    {
        var users = await SeedAsync();
        Assert.True(await WithDbAsync(AllLegacyReferencesAsync) > 0);

        var first = await RunAsync();

        Assert.False(first.AlreadyDone);
        Assert.Empty(first.FailedUserIds);
        Assert.Equal(4, first.CopiesCreated); // active built-in, no settings row, own active, dismissed with data
        Assert.True(first.ReferencesRewritten > 0);

        await WithDbAsync(async db =>
        {
            Assert.True(await BuiltInProgrammeUpgrade.IsDoneAsync(db));
            Assert.Equal(0, await AllLegacyReferencesAsync(db));
            Assert.Equal(0, await db.Sessions.IgnoreQueryFilters().CountAsync(s => s.CourseId > 0 && s.CourseId <= StudyProgramCatalog.CustomCourseIdOffset));

            // Copies: complete template programmes, exactly for the users who used it.
            foreach (var u in new[] { users.ActiveBuiltIn, users.NoSettingsRow, users.DismissedWithData })
            {
                var copy = await Programmes(db, u).SingleAsync();
                Assert.Equal(Template.Name, copy.Name);
                Assert.Equal(Template.Groups.Count, await db.CourseGroups.IgnoreQueryFilters().CountAsync(g => g.StudyProgramId == copy.Id));
                var settings = await db.Settings.IgnoreQueryFilters().AsNoTracking().SingleAsync(s => s.AuthUserId == u);
                Assert.Equal(copy.Id, settings.ActiveStudyProgramId);
                Assert.True(settings.LegacyBuiltInProgramDismissed);
            }
            Assert.Equal(2, await Programmes(db, users.OwnActiveProgramme).CountAsync());
            Assert.Equal(0, await Programmes(db, users.DismissedWithoutData).CountAsync());

            // Every reference of the users with data.
            await AssertDataRewrittenAsync(db, users.ActiveBuiltIn, await CopyCourseIdAsync(db, users.ActiveBuiltIn, 1));
            await AssertDataRewrittenAsync(db, users.NoSettingsRow, await CopyCourseIdAsync(db, users.NoSettingsRow, 1));
            var dismissedCopy = await Programmes(db, users.DismissedWithData).SingleAsync();
            var placeholder = await db.CustomCourses.IgnoreQueryFilters().AsNoTracking()
                .SingleAsync(c => c.StudyProgramId == dismissedCopy.Id && c.ArchivedAt != null);
            Assert.Equal("Alt-Kurs", placeholder.Name);
            await AssertDataRewrittenAsync(db, users.DismissedWithData, StudyProgramCatalog.ToPublicId(placeholder.Id));

            // Settings lists: active built-in user incl. the orphan id 23 (an archived course of the copy).
            var active = await db.Settings.IgnoreQueryFilters().AsNoTracking().SingleAsync(s => s.AuthUserId == users.ActiveBuiltIn);
            Assert.Equal(await CopyCourseIdsAsync(db, users.ActiveBuiltIn, 1, 2, 7),
                CommaSeparatedIds.Parse(active.SelectedCourseIds));
            var completed = CommaSeparatedIds.Parse(active.CompletedCourseIds);
            Assert.Equal(2, completed.Count);
            Assert.Equal(await CopyCourseIdAsync(db, users.ActiveBuiltIn, 3), completed[0]);
            var activeCopy = await Programmes(db, users.ActiveBuiltIn).SingleAsync();
            var orphan = await db.CustomCourses.IgnoreQueryFilters().AsNoTracking()
                .SingleAsync(c => c.StudyProgramId == activeCopy.Id && c.ArchivedAt != null);
            Assert.Equal(StudyProgramCatalog.ToPublicId(orphan.Id), completed[1]);

            // No settings row before: created, with the old default selection 1-4 mapped.
            var created = await db.Settings.IgnoreQueryFilters().AsNoTracking().SingleAsync(s => s.AuthUserId == users.NoSettingsRow);
            Assert.Equal(await CopyCourseIdsAsync(db, users.NoSettingsRow, 1, 2, 3, 4),
                CommaSeparatedIds.Parse(created.SelectedCourseIds));

            // Own active programme stays active; its own id survives in the list.
            var own = await db.Settings.IgnoreQueryFilters().AsNoTracking().SingleAsync(s => s.AuthUserId == users.OwnActiveProgramme);
            Assert.Equal(users.OwnProgramme, own.ActiveStudyProgramId);
            var ownList = CommaSeparatedIds.Parse(own.SelectedCourseIds);
            Assert.Equal(await CopyCourseIdAsync(db, users.OwnActiveProgramme, 1), ownList[0]);
            Assert.True(ownList[1] > StudyProgramCatalog.CustomCourseIdOffset);
            return 0;
        });

        var snapshot = await WithDbAsync(SnapshotAsync);

        // Second run: the marker skips it.
        var second = await RunAsync();
        Assert.True(second.AlreadyDone);

        // Resumed without the marker (an interrupted first run): nothing to do for anyone.
        await WithDbAsync(db => db.InstanceInfo.Where(i => i.Key == BuiltInProgrammeUpgrade.MarkerKey).ExecuteDeleteAsync());
        var third = await RunAsync();
        Assert.False(third.AlreadyDone);
        Assert.Equal(0, third.CopiesCreated);
        Assert.Equal(0, third.ReferencesRewritten);
        Assert.Equal(snapshot, await WithDbAsync(SnapshotAsync));
        Assert.True(await WithDbAsync(db => BuiltInProgrammeUpgrade.IsDoneAsync(db)));
    }

    [PostgresFact]
    public async Task Upgrade_OnPostgres_AFailingUserIsRolledBack_AndTheRetryFinishes()
    {
        var users = await SeedAsync();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync((_, userId) =>
            userId == users.DismissedWithData ? throw new IOException("disk full") : Task.CompletedTask));
        Assert.Contains($"ids {users.DismissedWithData}", error.Message);

        await WithDbAsync(async db =>
        {
            // The failed user: no copy, still on old ids (including the orphan 23), not marked.
            Assert.Equal(0, await Programmes(db, users.DismissedWithData).CountAsync());
            Assert.Equal(1, await db.Sessions.IgnoreQueryFilters().CountAsync(s => s.AuthUserId == users.DismissedWithData && s.CourseId == 23));
            Assert.True(await BuiltInProgrammeUpgrade.CountLegacyReferencesAsync(db, users.DismissedWithData) > 0);
            Assert.False(await BuiltInProgrammeUpgrade.IsDoneAsync(db));
            // The others went through.
            Assert.Equal(0, await BuiltInProgrammeUpgrade.CountLegacyReferencesAsync(db, users.ActiveBuiltIn));
            Assert.Equal(1, await Programmes(db, users.ActiveBuiltIn).CountAsync());
            return 0;
        });

        var retry = await RunAsync();
        Assert.Empty(retry.FailedUserIds);
        Assert.Equal(1, retry.CopiesCreated);
        await WithDbAsync(async db =>
        {
            Assert.Equal(0, await AllLegacyReferencesAsync(db));
            Assert.True(await BuiltInProgrammeUpgrade.IsDoneAsync(db));
            Assert.Equal(1, await Programmes(db, users.ActiveBuiltIn).CountAsync());
            return 0;
        });
    }

    [PostgresFact]
    public async Task Upgrade_OnPostgres_AReferenceLeftAfterTheRewrite_RollsTheUserBack()
    {
        var users = await SeedAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(async (db, userId) =>
        {
            if (userId != users.ActiveBuiltIn) return;
            db.Sessions.Add(new StudySessionEntity
            {
                AuthUserId = userId,
                CourseId = 9,
                CourseName = "late",
                StartTime = Now.AddDays(5),
                EndTime = Now.AddDays(5).AddHours(1),
                TimerModeId = 1,
            });
            await db.SaveChangesAsync();
        }));

        await WithDbAsync(async db =>
        {
            Assert.Equal(0, await Programmes(db, users.ActiveBuiltIn).CountAsync());
            Assert.Equal(0, await db.Sessions.IgnoreQueryFilters().CountAsync(s => s.AuthUserId == users.ActiveBuiltIn && s.CourseName == "late"));
            Assert.Equal(1, await db.Sessions.IgnoreQueryFilters().CountAsync(s => s.AuthUserId == users.ActiveBuiltIn && s.CourseId == 1));
            var settings = await db.Settings.IgnoreQueryFilters().AsNoTracking().SingleAsync(s => s.AuthUserId == users.ActiveBuiltIn);
            Assert.Equal("1,2,7", settings.SelectedCourseIds);
            Assert.False(settings.LegacyBuiltInProgramDismissed);
            Assert.False(await BuiltInProgrammeUpgrade.IsDoneAsync(db));
            return 0;
        });
    }

    private static async Task<string> SnapshotAsync(StudyLifeDb db)
    {
        var programmes = await db.StudyPrograms.IgnoreQueryFilters().CountAsync();
        var courses = await db.CustomCourses.IgnoreQueryFilters().CountAsync();
        var settings = await db.Settings.IgnoreQueryFilters().OrderBy(s => s.AuthUserId)
            .Select(s => s.AuthUserId + ":" + s.Version + ":" + s.ActiveStudyProgramId + ":" + s.SelectedCourseIds + ":" + s.CompletedCourseIds)
            .ToListAsync();
        var sessions = await db.Sessions.IgnoreQueryFilters().OrderBy(s => s.Id).Select(s => s.CourseId).ToListAsync();
        var keys = await db.SentReminders.IgnoreQueryFilters().OrderBy(r => r.Id).Select(r => r.Key).ToListAsync();
        return $"{programmes}|{courses}|{string.Join(";", settings)}|{string.Join(",", sessions)}|{string.Join(",", keys)}";
    }
}
