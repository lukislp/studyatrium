// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StudyLife.Server.Data;
using StudyLife.Server.Services;
using StudyLife.Shared;

namespace StudyLife.Server.Tests;

/// <summary>
/// The one-time upgrade that moves the former built-in programme (course ids 1-62 in code) into
/// a per-user copy, run against a real SQLite database with users in every situation the
/// upgrade has to tell apart. Every test gets its own factory (own database): the upgrade works
/// on all users at once, and the marker it sets is instance-wide.
///
/// Each test starts like a production database right after the release was deployed: the users
/// below are inserted with references to the old ids, the "done" marker is removed, then the
/// upgrade runs again (the seeded user 1 already went through it at host start and has nothing
/// left to do, which itself proves the no-op path).
/// </summary>
public sealed class BuiltInProgrammeUpgradeTests : IDisposable
{
    private readonly CustomWebApplicationFactory _factory = new();
    private static readonly DateTime Now = new(2026, 12, 17, 9, 0, 0);
    private static StudyProgramTemplate Template => StudyProgramTemplates.AppliedAi;

    public BuiltInProgrammeUpgradeTests() => _factory.CreateClient();

    public void Dispose() => _factory.Dispose();

    // ── Scenario data ────────────────────────────────────────────────────────────────────────

    /// <summary>Ids of the users of one scenario database.</summary>
    private sealed record Users(int NoSettingsRow, int NotDismissedWithOwnProgramme, int DismissedWithoutData,
        int DismissedWithData, int DismissedWithoutAnyProgramme, int OwnProgrammeOfNotDismissed, int OwnProgrammeOfDismissed);

    private Task<int> AddUserAsync(StudyLifeDb db, string name) => AddAsync(db, new AuthUserEntity { DisplayName = name, CreatedAt = Now });

    private static async Task<int> AddAsync(StudyLifeDb db, AuthUserEntity user)
    {
        db.AuthUsers.Add(user);
        await db.SaveChangesAsync();
        return user.Id;
    }

    private static async Task<int> AddOwnProgrammeAsync(StudyLifeDb db, int userId, string name)
    {
        var stored = await StudyProgramWriter.InsertAsync(db, userId, new CreateStudyProgramRequestDto
        {
            Name = name,
            Courses = new List<CreateStudyProgramCourseDto> { new() { Semester = 1, Name = name + " course", Ects = 5 } },
        }, Now.AddDays(-100));
        return stored.Program.Id;
    }

    /// <summary>Every table and key that can hold a course id, for one user, on old ids.</summary>
    private static void AddLegacyData(StudyLifeDb db, int userId, int sessionCourse = 1)
    {
        db.Sessions.AddRange(
            new StudySessionEntity
            {
                AuthUserId = userId,
                CourseId = sessionCourse,
                CourseName = "Künstliche Intelligenz (alt)",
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

    private async Task<Users> SeedScenarioAsync() => await _factory.WithDbAsync(async db =>
    {
        // 1. Never saved settings: the built-in programme was their default.
        var noSettings = await AddUserAsync(db, "no-settings");
        AddLegacyData(db, noSettings);

        // 2. Kept the built-in programme next to an own (active) one; lists on old ids, plus an
        //    id of their own programme that must survive.
        var notDismissed = await AddUserAsync(db, "not-dismissed");
        var ownOfNotDismissed = await AddOwnProgrammeAsync(db, notDismissed, "Own A");
        var ownCourse = StudyProgramCatalog.ToPublicId(await db.CustomCourses.IgnoreQueryFilters()
            .Where(c => c.StudyProgramId == ownOfNotDismissed).Select(c => c.Id).SingleAsync());
        db.Settings.Add(new UserSettingsEntity
        {
            AuthUserId = notDismissed,
            LegacyBuiltInProgramDismissed = false,
            ActiveStudyProgramId = ownOfNotDismissed,
            SelectedCourseIds = $"1,7,{ownCourse}",
            CompletedCourseIds = "3",
        });

        // 3. Hid it and has nothing on it: no copy, nothing changes.
        var dismissedWithout = await AddUserAsync(db, "dismissed-without-data");
        var ownOfDismissed = await AddOwnProgrammeAsync(db, dismissedWithout, "Own B");
        db.Settings.Add(new UserSettingsEntity
        {
            AuthUserId = dismissedWithout,
            LegacyBuiltInProgramDismissed = true,
            ActiveStudyProgramId = ownOfDismissed,
            SelectedCourseIds = "",
            CompletedCourseIds = "",
        });

        // 4. Hid it but still has data on it, one session on an id the template no longer has
        //    (23), no active programme: copy with an archived course for 23, copy becomes active.
        var dismissedWith = await AddUserAsync(db, "dismissed-with-data");
        db.Settings.Add(new UserSettingsEntity
        {
            AuthUserId = dismissedWith,
            LegacyBuiltInProgramDismissed = true,
            ActiveStudyProgramId = null,
            SelectedCourseIds = "",
            CompletedCourseIds = "",
        });
        AddLegacyData(db, dismissedWith, sessionCourse: 23);

        // 5. Hid it, no data, no programme at all and still "active" on a deleted programme.
        var noProgramme = await AddUserAsync(db, "dismissed-without-programme");
        db.Settings.Add(new UserSettingsEntity
        {
            AuthUserId = noProgramme,
            LegacyBuiltInProgramDismissed = true,
            ActiveStudyProgramId = 987654,
            SelectedCourseIds = "",
            CompletedCourseIds = "",
        });

        await db.SaveChangesAsync();
        await db.InstanceInfo.Where(i => i.Key == BuiltInProgrammeUpgrade.MarkerKey).ExecuteDeleteAsync();
        return new Users(noSettings, notDismissed, dismissedWithout, dismissedWith, noProgramme, ownOfNotDismissed, ownOfDismissed);
    });

    private Task<BuiltInProgrammeUpgradeResult> RunAsync(Func<StudyLifeDb, int, Task>? afterRewrite = null) =>
        _factory.WithDbAsync(async db =>
        {
            using var scope = _factory.Services.CreateScope();
            var upgrade = ActivatorUtilities.CreateInstance<BuiltInProgrammeUpgrade>(scope.ServiceProvider, db);
            upgrade.AfterRewriteForTests = afterRewrite;
            return await upgrade.RunAsync();
        });

    private Task<T> ReadAsync<T>(Func<StudyLifeDb, Task<T>> read) => _factory.WithDbAsync(read);

    private static IQueryable<StudyProgramEntity> Programmes(StudyLifeDb db, int userId) =>
        db.StudyPrograms.IgnoreQueryFilters().AsNoTracking().Where(p => p.AuthUserId == userId);

    /// <summary>Public id of the course of <paramref name="userId"/>'s copy that had the former id.</summary>
    private static async Task<int> CopyCourseIdAsync(StudyLifeDb db, int userId, int legacyId)
    {
        var name = Template.Courses.Single(c => c.LegacyId == legacyId).Name;
        var copy = await Programmes(db, userId).SingleAsync(p => p.Name == Template.Name);
        var id = await db.CustomCourses.IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.StudyProgramId == copy.Id && c.Name == name).Select(c => c.Id).SingleAsync();
        return StudyProgramCatalog.ToPublicId(id);
    }

    // ── The scenarios ────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Upgrade_GivesACopyToExactlyTheUsersWhoUsedTheBuiltInProgramme()
    {
        var users = await SeedScenarioAsync();

        var result = await RunAsync();

        Assert.False(result.AlreadyDone);
        Assert.Empty(result.FailedUserIds);
        Assert.Equal(3, result.CopiesCreated);
        await ReadAsync(async db =>
        {
            Assert.Equal(1, await Programmes(db, users.NoSettingsRow).CountAsync());
            Assert.Equal(2, await Programmes(db, users.NotDismissedWithOwnProgramme).CountAsync());
            Assert.Equal(1, await Programmes(db, users.DismissedWithoutData).CountAsync());
            Assert.Equal(1, await Programmes(db, users.DismissedWithData).CountAsync());
            Assert.Equal(0, await Programmes(db, users.DismissedWithoutAnyProgramme).CountAsync());
            Assert.True(await BuiltInProgrammeUpgrade.IsDoneAsync(db));

            // The copy is a complete, ordinary programme: every template course and group.
            var copy = await Programmes(db, users.NoSettingsRow).SingleAsync();
            Assert.Equal(Template.Name, copy.Name);
            Assert.Equal(Template.Courses.Count, await db.CustomCourses.IgnoreQueryFilters().CountAsync(c => c.StudyProgramId == copy.Id));
            Assert.Equal(Template.Groups.Count, await db.CourseGroups.IgnoreQueryFilters().CountAsync(g => g.StudyProgramId == copy.Id));
            return 0;
        });
    }

    [Fact]
    public async Task Upgrade_RewritesEveryReference_AndKeepsTheRestOfEachRow()
    {
        var users = await SeedScenarioAsync();

        await RunAsync();

        await ReadAsync(async db =>
        {
            var u = users.NoSettingsRow;
            Assert.Equal(0, await BuiltInProgrammeUpgrade.CountLegacyReferencesAsync(db, u));

            var sessions = await db.Sessions.IgnoreQueryFilters().AsNoTracking().Where(s => s.AuthUserId == u).OrderBy(s => s.StartTime).ToListAsync();
            Assert.Equal(await CopyCourseIdAsync(db, u, 1), sessions[0].CourseId);
            Assert.Equal("Künstliche Intelligenz (alt)", sessions[0].CourseName); // frozen name kept
            Assert.Equal("#112233", sessions[0].CourseColor); // and the colour
            Assert.True(sessions[0].IsCompleted);
            Assert.Equal(await CopyCourseIdAsync(db, u, 5), sessions[1].CourseId);

            var notes = await db.Notes.IgnoreQueryFilters().AsNoTracking().Where(n => n.AuthUserId == u).ToListAsync();
            Assert.Equal(await CopyCourseIdAsync(db, u, 3), notes.Single(n => n.Title == "on 3").CourseId);
            Assert.Null(notes.Single(n => n.Title == "no course").CourseId);

            var goal = await db.CourseGoals.IgnoreQueryFilters().AsNoTracking().SingleAsync(g => g.AuthUserId == u);
            Assert.Equal(await CopyCourseIdAsync(db, u, 2), goal.CourseId);
            Assert.Equal(1.7m, goal.Grade);
            Assert.Equal("Topic A,Topic B", goal.CompletedTopics);
            Assert.Equal("exam", goal.Tag);
            Assert.Equal("done", goal.CompletionNote);
            Assert.NotNull(goal.CompletedAt);

            var template = await db.SessionTemplates.IgnoreQueryFilters().AsNoTracking().SingleAsync(t => t.AuthUserId == u);
            Assert.Equal(await CopyCourseIdAsync(db, u, 4), template.CourseId);
            Assert.Equal("#778899", template.CourseColor);

            var resource = await db.CourseResources.IgnoreQueryFilters().AsNoTracking().SingleAsync(r => r.AuthUserId == u);
            Assert.Equal(await CopyCourseIdAsync(db, u, 5), resource.CourseId);

            var keys = await db.SentReminders.IgnoreQueryFilters().AsNoTracking().Where(r => r.AuthUserId == u).Select(r => r.Key).ToListAsync();
            Assert.Contains($"coursegoal:{await CopyCourseIdAsync(db, u, 2)}:reminder0d", keys);
            Assert.Contains($"courseinactivity:{await CopyCourseIdAsync(db, u, 5)}:2026-12-01", keys);
            Assert.Contains($"coursealmostdone:{await CopyCourseIdAsync(db, u, 4)}:2026-W50", keys);
            Assert.Contains("weeklygoalnudge:2026-W50", keys); // not course-keyed: untouched

            // The timer holds no course id: left exactly as it was.
            var timer = await db.TimerState.IgnoreQueryFilters().AsNoTracking().SingleAsync(t => t.AuthUserId == u);
            Assert.True(timer.IsRunning);
            Assert.Equal(2, timer.CurrentRound);

            // No settings row before: created, the old default selection (1-4) mapped, copy active.
            var settings = await db.Settings.IgnoreQueryFilters().AsNoTracking().SingleAsync(s => s.AuthUserId == u);
            var copy = await Programmes(db, u).SingleAsync();
            Assert.Equal(copy.Id, settings.ActiveStudyProgramId);
            var expectedSelection = new List<int>();
            foreach (var id in new[] { 1, 2, 3, 4 }) expectedSelection.Add(await CopyCourseIdAsync(db, u, id));
            Assert.Equal(expectedSelection, CommaSeparatedIds.Parse(settings.SelectedCourseIds));
            Assert.True(settings.LegacyBuiltInProgramDismissed); // the per-user "done" mark
            return 0;
        });
    }

    [Fact]
    public async Task Upgrade_KeepsAnActiveOwnProgramme_AndIdsThatWereNeverBuiltIn()
    {
        var users = await SeedScenarioAsync();
        var versionBefore = await ReadAsync(db => db.Settings.IgnoreQueryFilters().AsNoTracking()
            .Where(s => s.AuthUserId == users.NotDismissedWithOwnProgramme).Select(s => s.Version).SingleAsync());

        await RunAsync();

        await ReadAsync(async db =>
        {
            var u = users.NotDismissedWithOwnProgramme;
            var settings = await db.Settings.IgnoreQueryFilters().AsNoTracking().SingleAsync(s => s.AuthUserId == u);
            Assert.Equal(users.OwnProgrammeOfNotDismissed, settings.ActiveStudyProgramId);
            var ownCourse = StudyProgramCatalog.ToPublicId(await db.CustomCourses.IgnoreQueryFilters()
                .Where(c => c.StudyProgramId == users.OwnProgrammeOfNotDismissed).Select(c => c.Id).SingleAsync());
            Assert.Equal(new[] { await CopyCourseIdAsync(db, u, 1), await CopyCourseIdAsync(db, u, 7), ownCourse },
                CommaSeparatedIds.Parse(settings.SelectedCourseIds));
            Assert.Equal(new[] { await CopyCourseIdAsync(db, u, 3) }, CommaSeparatedIds.Parse(settings.CompletedCourseIds));
            // A client still holding the old lists must re-read before writing.
            Assert.True(settings.Version > versionBefore);
            return 0;
        });
    }

    [Fact]
    public async Task Upgrade_LeavesAUserWhoHidTheProgrammeWithoutDataUntouched()
    {
        var users = await SeedScenarioAsync();
        var before = await ReadAsync(db => db.Settings.IgnoreQueryFilters().AsNoTracking().SingleAsync(s => s.AuthUserId == users.DismissedWithoutData));

        await RunAsync();

        var after = await ReadAsync(db => db.Settings.IgnoreQueryFilters().AsNoTracking().SingleAsync(s => s.AuthUserId == users.DismissedWithoutData));
        Assert.Equal(before.Version, after.Version);
        Assert.Equal(users.OwnProgrammeOfDismissed, after.ActiveStudyProgramId);
        Assert.Equal("", after.SelectedCourseIds);
    }

    [Fact]
    public async Task Upgrade_GivesAUserWhoHidTheProgrammeButHasDataACopy_WithAnArchivedCourseForAnUnknownOldId()
    {
        var users = await SeedScenarioAsync();

        await RunAsync();

        await ReadAsync(async db =>
        {
            var u = users.DismissedWithData;
            var copy = await Programmes(db, u).SingleAsync();
            var settings = await db.Settings.IgnoreQueryFilters().AsNoTracking().SingleAsync(s => s.AuthUserId == u);
            Assert.Equal(copy.Id, settings.ActiveStudyProgramId); // none was active
            Assert.Equal("", settings.SelectedCourseIds); // hid it: the old default selection is not forced on them

            // Former id 23 is not in the template: an archived course of the copy keeps the session.
            var courses = await db.CustomCourses.IgnoreQueryFilters().AsNoTracking().Where(c => c.StudyProgramId == copy.Id).ToListAsync();
            Assert.Equal(Template.Courses.Count + 1, courses.Count);
            var placeholder = Assert.Single(courses, c => c.ArchivedAt != null);
            Assert.Equal("Künstliche Intelligenz (alt)", placeholder.Name); // named after the session
            Assert.Equal("#112233", placeholder.Color);
            var session = await db.Sessions.IgnoreQueryFilters().AsNoTracking().Where(s => s.AuthUserId == u).OrderBy(s => s.StartTime).FirstAsync();
            Assert.Equal(StudyProgramCatalog.ToPublicId(placeholder.Id), session.CourseId);
            Assert.Equal(0, await BuiltInProgrammeUpgrade.CountLegacyReferencesAsync(db, u));
            return 0;
        });
    }

    [Fact]
    public async Task Upgrade_ClearsADanglingActiveProgramme_WithoutACopy()
    {
        var users = await SeedScenarioAsync();

        await RunAsync();

        var settings = await ReadAsync(db => db.Settings.IgnoreQueryFilters().AsNoTracking().SingleAsync(s => s.AuthUserId == users.DismissedWithoutAnyProgramme));
        Assert.Null(settings.ActiveStudyProgramId);
    }

    [Fact]
    public async Task Upgrade_IsIdempotent_TheMarkerSkipsIt_AndARerunWithoutTheMarkerChangesNothing()
    {
        var users = await SeedScenarioAsync();
        await RunAsync();
        var snapshot = await ReadAsync(async db => new
        {
            Programmes = await db.StudyPrograms.IgnoreQueryFilters().CountAsync(),
            Courses = await db.CustomCourses.IgnoreQueryFilters().CountAsync(),
            Versions = await db.Settings.IgnoreQueryFilters().OrderBy(s => s.AuthUserId).Select(s => s.Version).ToListAsync(),
            Sessions = await db.Sessions.IgnoreQueryFilters().OrderBy(s => s.Id).Select(s => s.CourseId).ToListAsync(),
        });

        var second = await RunAsync();
        Assert.True(second.AlreadyDone);

        // Resumed after an interrupted run (marker missing): every user is already done.
        await _factory.WithDbAsync(db => db.InstanceInfo.Where(i => i.Key == BuiltInProgrammeUpgrade.MarkerKey).ExecuteDeleteAsync());
        var third = await RunAsync();
        Assert.False(third.AlreadyDone);
        Assert.Equal(0, third.CopiesCreated);
        Assert.Equal(0, third.ReferencesRewritten);

        var after = await ReadAsync(async db => new
        {
            Programmes = await db.StudyPrograms.IgnoreQueryFilters().CountAsync(),
            Courses = await db.CustomCourses.IgnoreQueryFilters().CountAsync(),
            Versions = await db.Settings.IgnoreQueryFilters().OrderBy(s => s.AuthUserId).Select(s => s.Version).ToListAsync(),
            Sessions = await db.Sessions.IgnoreQueryFilters().OrderBy(s => s.Id).Select(s => s.CourseId).ToListAsync(),
        });
        Assert.Equal(snapshot.Programmes, after.Programmes);
        Assert.Equal(snapshot.Courses, after.Courses);
        Assert.Equal(snapshot.Versions, after.Versions);
        Assert.Equal(snapshot.Sessions, after.Sessions);
        Assert.True(await ReadAsync(db => BuiltInProgrammeUpgrade.IsDoneAsync(db)));
        Assert.True(users.NoSettingsRow > 0);
    }

    [Fact]
    public async Task Upgrade_AFailureRollsBackOnlyThatUser_StopsStartup_AndTheNextRunFinishesTheJob()
    {
        var users = await SeedScenarioAsync();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync((_, userId) =>
            userId == users.DismissedWithData ? throw new IOException("disk full") : Task.CompletedTask));
        Assert.Contains($"ids {users.DismissedWithData}", error.Message);

        await ReadAsync(async db =>
        {
            // The failed user: exactly as before (no copy, old ids, not marked).
            Assert.Equal(0, await Programmes(db, users.DismissedWithData).CountAsync());
            Assert.Equal(1, await db.Sessions.IgnoreQueryFilters().CountAsync(s => s.AuthUserId == users.DismissedWithData && s.CourseId == 23));
            Assert.True(await BuiltInProgrammeUpgrade.CountLegacyReferencesAsync(db, users.DismissedWithData) > 0);
            // Everybody else went through, and the instance is not marked done.
            Assert.Equal(0, await BuiltInProgrammeUpgrade.CountLegacyReferencesAsync(db, users.NoSettingsRow));
            Assert.Equal(1, await Programmes(db, users.NoSettingsRow).CountAsync());
            Assert.False(await BuiltInProgrammeUpgrade.IsDoneAsync(db));
            return 0;
        });

        var retry = await RunAsync();
        Assert.Empty(retry.FailedUserIds);
        Assert.Equal(1, retry.CopiesCreated); // only the user that failed before
        await ReadAsync(async db =>
        {
            Assert.Equal(1, await Programmes(db, users.DismissedWithData).CountAsync());
            Assert.Equal(1, await Programmes(db, users.NoSettingsRow).CountAsync());
            Assert.Equal(0, await BuiltInProgrammeUpgrade.CountLegacyReferencesAsync(db, users.DismissedWithData));
            Assert.True(await BuiltInProgrammeUpgrade.IsDoneAsync(db));
            return 0;
        });
    }

    [Fact]
    public async Task Upgrade_AReferenceLeftAfterTheRewrite_AbortsThatUsersTransaction()
    {
        var users = await SeedScenarioAsync();

        // Something the rewrite does not know about writes an old id inside the transaction: the
        // verification query must catch it and roll the user back.
        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(async (db, userId) =>
        {
            if (userId != users.NoSettingsRow) return;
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

        await ReadAsync(async db =>
        {
            Assert.Equal(0, await Programmes(db, users.NoSettingsRow).CountAsync());
            Assert.Equal(0, await db.Sessions.IgnoreQueryFilters().CountAsync(s => s.AuthUserId == users.NoSettingsRow && s.CourseName == "late"));
            Assert.Equal(1, await db.Sessions.IgnoreQueryFilters().CountAsync(s => s.AuthUserId == users.NoSettingsRow && s.CourseId == 1));
            Assert.False(await BuiltInProgrammeUpgrade.IsDoneAsync(db));
            return 0;
        });
    }

    [Fact]
    public async Task Upgrade_SeededUserOfAFreshDatabase_HasTheirCopyAfterHostStart()
    {
        // No scenario: what every test database (and a brand-new self-hosted instance) looks like.
        await ReadAsync(async db =>
        {
            Assert.True(await BuiltInProgrammeUpgrade.IsDoneAsync(db));
            var copy = await Programmes(db, 1).SingleAsync();
            Assert.Equal(SeededProgramme.ProgramId, copy.Id);
            var settings = await db.Settings.IgnoreQueryFilters().AsNoTracking().SingleAsync(s => s.AuthUserId == 1);
            Assert.Equal(copy.Id, settings.ActiveStudyProgramId);
            Assert.Equal(new[] { 1, 2, 3, 4 }.Select(SeededProgramme.Id), CommaSeparatedIds.Parse(settings.SelectedCourseIds));
            return 0;
        });
    }
}

/// <summary>
/// The upgrade's queries also run on Postgres (the production database): every one of them must
/// translate with the Npgsql provider. Model-only (no connection is opened), like
/// StudyLifeDbEdgeTests; the SQLite tests above cover the behaviour.
/// </summary>
public class BuiltInProgrammeUpgradePostgresTranslationTests
{
    private static StudyLifeDbPostgres NewPostgresContext() =>
        new(new DbContextOptionsBuilder<StudyLifeDbPostgres>()
            .UseNpgsql("Host=localhost;Database=studylife-model-only;Username=x;Password=x")
            .Options, new TestCurrentUserAccessor());

    [Fact]
    public void EveryLegacyReferenceQuery_TranslatesForPostgres()
    {
        using var db = NewPostgresContext();
        var sql = new[]
        {
            BuiltInProgrammeUpgrade.LegacySessions(db, 7).ToQueryString(),
            BuiltInProgrammeUpgrade.LegacyGoals(db, 7).ToQueryString(),
            BuiltInProgrammeUpgrade.LegacyTemplates(db, 7).ToQueryString(),
            BuiltInProgrammeUpgrade.LegacyNotes(db, 7).ToQueryString(),
            BuiltInProgrammeUpgrade.LegacyResources(db, 7).ToQueryString(),
            BuiltInProgrammeUpgrade.CourseReminders(db, 7).ToQueryString(),
        };

        Assert.All(sql.Take(5), q => Assert.Contains("100000", q)); // the id range is in the SQL, not client-side
        Assert.Contains("LIKE", sql[5]); // the reminder prefixes become a server-side LIKE
        Assert.All(sql, q => Assert.Contains("\"AuthUserId\"", q));
    }

    [Fact]
    public void EveryCourseIdColumnOfTheModel_IsOneTheUpgradeRewrites()
    {
        // A new table with a CourseId column must be added to the upgrade (and to
        // CourseDataCascade) - this fails until it is.
        using var db = NewPostgresContext();
        var withCourseId = db.Model.GetEntityTypes()
            .Where(e => e.FindProperty("CourseId") != null)
            .Select(e => e.ClrType)
            .ToHashSet();

        Assert.Equal(new HashSet<Type>
        {
            typeof(StudySessionEntity), typeof(NoteEntity), typeof(CourseGoalEntity),
            typeof(SessionTemplateEntity), typeof(CourseResourceEntity),
            // Created after the built-in programme was retired, so they never hold a legacy id
            // (1-62) and there is nothing to rewrite; they only follow the course (CourseDataCascade).
            typeof(AssessmentGroupEntity), typeof(AssessmentEntity),
        }, withCourseId);
    }
}
