// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using Microsoft.EntityFrameworkCore;
using StudyLife.Server.Services;
using StudyLife.Shared;

namespace StudyLife.Server.Data;

/// <summary>What one run of <see cref="BuiltInProgrammeUpgrade"/> did.</summary>
public sealed record BuiltInProgrammeUpgradeResult(bool AlreadyDone, int UsersChecked, int CopiesCreated,
    int ReferencesRewritten, IReadOnlyList<int> FailedUserIds);

/// <summary>
/// One-time data step of the release that moved the former built-in programme (the degree in
/// code, course ids 1-62 shared by every user) into the database: every user who used it gets
/// an ordinary programme of their own (a copy of <see cref="StudyProgramTemplates.AppliedAi"/>)
/// and every reference to an old id is rewritten to the copy's course ids.
///
/// Who gets a copy: a user whose data references an old id anywhere (sessions, notes, course
/// goals, session templates, course resources, the selected/completed course lists of the
/// settings, course-keyed sent-reminder markers), or who had not hidden the built-in programme
/// (settings column BuiltInProgramDismissed false, or no settings row at all - the built-in
/// programme was then the default). A user who hid it and has no such data gets nothing.
///
/// Per user, in ONE transaction: lock the user's settings row, collect the references, create the
/// copy (plus one archived course for an old id the template no longer has), rewrite every
/// reference, make the copy the active programme when none (or a missing one) was active, set
/// BuiltInProgramDismissed = true as the per-user "done" mark, then count every reference to an
/// old id that is still left - anything left aborts that user's transaction (rolled back, logged).
/// The caches of every migrated user are bumped after the commit.
///
/// Idempotent and resumable: a migrated user has the mark set and no old ids left, so a second
/// pass leaves them alone; when every user went through, the instance-wide marker
/// (<see cref="MarkerKey"/> in InstanceInfo) makes later starts skip the step altogether. If any
/// user failed, the run throws after trying every user: startup stops before the new code serves
/// anything, the users that went through stay migrated (still valid for the previous release:
/// their copy is an ordinary custom programme there), and the next start retries the rest.
///
/// Runs right after Database.Migrate() in the migrating process (Program.cs), like
/// <see cref="PlaintextLinkTokenUpgrade"/>. A non-migrating process (the worker) waits for the
/// marker before it starts (Program.cs, WaitForPendingMigrationsAsync).
/// </summary>
public sealed class BuiltInProgrammeUpgrade
{
    /// <summary>InstanceInfo key of the "every user is migrated" marker.</summary>
    public const string MarkerKey = "builtin-programme-upgrade";
    public const string MarkerDone = "done";

    private readonly StudyLifeDb _db;
    private readonly SettingsCacheVersion _settingsCache;
    private readonly SessionHistoryCacheVersion _historyCache;
    private readonly ILogger<BuiltInProgrammeUpgrade> _logger;
    private readonly TimeProvider _time;

    public BuiltInProgrammeUpgrade(StudyLifeDb db, SettingsCacheVersion settingsCache,
        SessionHistoryCacheVersion historyCache, ILogger<BuiltInProgrammeUpgrade> logger, TimeProvider? time = null)
    {
        _db = db;
        _settingsCache = settingsCache;
        _historyCache = historyCache;
        _logger = logger;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Test seam: runs inside a user's transaction after the rewrite and before the
    /// verification, to prove that a failure there rolls the user back.</summary>
    internal Func<StudyLifeDb, int, Task>? AfterRewriteForTests { get; set; }

    public static async Task<bool> IsDoneAsync(StudyLifeDb db, CancellationToken ct = default) =>
        await db.InstanceInfo.AsNoTracking().AnyAsync(i => i.Key == MarkerKey && i.Value == MarkerDone, ct);

    public async Task<BuiltInProgrammeUpgradeResult> RunAsync(CancellationToken ct = default)
    {
        if (await IsDoneAsync(_db, ct))
        {
            await WarnAboutStragglersAsync(ct);
            return new BuiltInProgrammeUpgradeResult(true, 0, 0, 0, Array.Empty<int>());
        }

        var userIds = await _db.AuthUsers.AsNoTracking().OrderBy(u => u.Id).Select(u => u.Id).ToListAsync(ct);
        var failed = new List<int>();
        var copies = 0;
        var rewritten = 0;
        foreach (var userId in userIds)
        {
            try
            {
                var outcome = await UpgradeUserAsync(userId, ct);
                if (outcome.CopyCreated) copies++;
                rewritten += outcome.ReferencesRewritten;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed.Add(userId);
                _logger.LogError(ex, "Built-in programme upgrade failed for user {UserId}; their data was left unchanged", userId);
            }
            finally
            {
                _db.ChangeTracker.Clear();
            }
        }

        var result = new BuiltInProgrammeUpgradeResult(false, userIds.Count, copies, rewritten, failed);
        if (failed.Count > 0)
        {
            throw new InvalidOperationException(
                $"Built-in programme upgrade failed for {failed.Count} of {userIds.Count} user(s) "
                + $"(ids {string.Join(", ", failed)}). Their data is unchanged; users that went through stay "
                + "migrated. Startup is stopped so the new release never serves unmigrated data - see the "
                + "logged errors, then restart to retry.");
        }

        _db.InstanceInfo.Add(new InstanceInfoEntity { Key = MarkerKey, Value = MarkerDone });
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // A second process starting at the same moment went through every user as well (each
            // user is locked, so nobody got two copies) and set the marker first.
            _db.ChangeTracker.Clear();
            if (!await IsDoneAsync(_db, ct)) throw;
        }
        _logger.LogInformation(
            "Built-in programme upgrade done: {Users} user(s) checked, {Copies} copy(ies) created, {References} reference(s) rewritten",
            result.UsersChecked, result.CopiesCreated, result.ReferencesRewritten);
        return result;
    }

    internal sealed record UserOutcome(bool CopyCreated, int ReferencesRewritten);

    internal async Task<UserOutcome> UpgradeUserAsync(int userId, CancellationToken ct = default)
    {
        await EnsureSettingsRowAsync(userId, ct);

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);

        // Lock the user's settings row first (a no-op write): a second migrating process working on
        // the same user waits here and then sees the "done" mark instead of making a second copy.
        await _db.Settings.IgnoreQueryFilters().Where(s => s.AuthUserId == userId)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.Version, s => s.Version), ct);

        var settings = await _db.Settings.IgnoreQueryFilters().SingleAsync(s => s.AuthUserId == userId, ct);
        var references = await CollectReferencesAsync(userId, settings, ct);
        var needsCopy = references.Any || !settings.LegacyBuiltInProgramDismissed;
        var now = _time.GetUtcNow().UtcDateTime;
        var rewritten = 0;

        if (needsCopy)
        {
            var copy = await LegacyBuiltInProgramme.CreateCopyAsync(_db, userId, references.Orphans, now);
            rewritten = await RewriteAsync(userId, settings, references, copy.Map, ct);
            if (settings.ActiveStudyProgramId is not int active || !await ProgrammeExistsAsync(userId, active, ct))
                settings.ActiveStudyProgramId = copy.Program.Program.Id;
            _logger.LogInformation(
                "Built-in programme upgrade: user {UserId} got programme {ProgramId}, {References} reference(s) rewritten",
                userId, copy.Program.Program.Id, rewritten);
        }
        else
        {
            // No copy (needsCopy is false, so the user is already marked): only the active
            // programme may need fixing - the hidden built-in programme was still the active one
            // (or a deleted one was), so the oldest own programme takes over, or none.
            int? target = settings.ActiveStudyProgramId is int active && await ProgrammeExistsAsync(userId, active, ct)
                ? active
                : await _db.StudyPrograms.IgnoreQueryFilters().AsNoTracking()
                    .Where(p => p.AuthUserId == userId)
                    .OrderBy(p => p.CreatedAt).ThenBy(p => p.Id)
                    .Select(p => (int?)p.Id).FirstOrDefaultAsync(ct);
            if (target == settings.ActiveStudyProgramId)
            {
                // Nothing to do: hid the built-in programme without leaving data on it, or already
                // migrated by an earlier (interrupted) run or a concurrent process. No write, no
                // version bump; the transaction only held the lock.
                return new UserOutcome(false, 0);
            }
            settings.ActiveStudyProgramId = target;
        }

        settings.LegacyBuiltInProgramDismissed = true;
        // A client still holding the old lists must re-read them before it can write (409).
        settings.Version++;
        await _db.SaveChangesAsync(ct);

        if (AfterRewriteForTests is { } hook) await hook(_db, userId);

        var left = await CountLegacyReferencesAsync(_db, userId, ct);
        if (left > 0)
        {
            throw new InvalidOperationException(
                $"{left} reference(s) to former built-in course ids are left for user {userId} after the rewrite; rolled back.");
        }

        await transaction.CommitAsync(ct);

        await _settingsCache.BumpAsync(userId);
        await _historyCache.BumpAsync(userId);
        return new UserOutcome(needsCopy, rewritten);
    }

    /// <summary>A user without a settings row had the built-in programme as the default; the row
    /// carries the per-user mark, so it is created first (on its own: a concurrent process may
    /// create it at the same moment, which the unique index turns into a harmless failure here).</summary>
    private async Task EnsureSettingsRowAsync(int userId, CancellationToken ct)
    {
        if (await _db.Settings.IgnoreQueryFilters().AnyAsync(s => s.AuthUserId == userId, ct)) return;
        // Explicitly "not dismissed": the built-in programme was this user's default.
        _db.Settings.Add(new UserSettingsEntity { AuthUserId = userId, LegacyBuiltInProgramDismissed = false });
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Fine if a concurrent process created it in the meantime; anything else is rethrown.
            _db.ChangeTracker.Clear();
            if (!await _db.Settings.IgnoreQueryFilters().AsNoTracking().AnyAsync(s => s.AuthUserId == userId, ct)) throw;
        }
        _db.ChangeTracker.Clear();
    }

    private Task<bool> ProgrammeExistsAsync(int userId, int programId, CancellationToken ct) =>
        _db.StudyPrograms.IgnoreQueryFilters().AnyAsync(p => p.AuthUserId == userId && p.Id == programId, ct);

    internal sealed record LegacyReferences(
        IReadOnlySet<int> Ids,
        IReadOnlyList<LegacyOrphanCourse> Orphans,
        IReadOnlyList<SentReminderEntity> Reminders)
    {
        public bool Any => Ids.Count > 0;
    }

    private const int Offset = StudyProgramCatalog.CustomCourseIdOffset;

    private async Task<LegacyReferences> CollectReferencesAsync(int userId, UserSettingsEntity settings, CancellationToken ct)
    {
        var ids = new HashSet<int>();
        var names = new Dictionary<int, (string? Name, string? Color)>();
        void Note(int id, string? name, string? color)
        {
            ids.Add(id);
            var known = names.GetValueOrDefault(id);
            names[id] = (string.IsNullOrWhiteSpace(known.Name) ? name : known.Name, string.IsNullOrWhiteSpace(known.Color) ? color : known.Color);
        }

        foreach (var s in await LegacySessions(_db, userId).Select(s => new { s.CourseId, s.CourseName, s.CourseColor }).Distinct().ToListAsync(ct))
            Note(s.CourseId, s.CourseName, s.CourseColor);
        foreach (var g in await LegacyGoals(_db, userId).Select(g => new { g.CourseId, g.CourseName }).ToListAsync(ct))
            Note(g.CourseId, g.CourseName, null);
        foreach (var t in await LegacyTemplates(_db, userId).Select(t => new { t.CourseId, t.CourseName, t.CourseColor }).Distinct().ToListAsync(ct))
            Note(t.CourseId, t.CourseName, t.CourseColor);
        foreach (var id in await LegacyNotes(_db, userId).Select(n => n.CourseId!.Value).Distinct().ToListAsync(ct))
            Note(id, null, null);
        foreach (var id in await LegacyResources(_db, userId).Select(r => r.CourseId).Distinct().ToListAsync(ct))
            Note(id, null, null);
        foreach (var id in CommaSeparatedIds.Parse(settings.SelectedCourseIds).Concat(CommaSeparatedIds.Parse(settings.CompletedCourseIds)))
            if (LegacyBuiltInProgramme.IsLegacyId(id)) Note(id, null, null);

        var reminders = new List<SentReminderEntity>();
        foreach (var reminder in await CourseReminders(_db, userId).ToListAsync(ct))
        {
            if (CourseReminderKeys.TryParseCourseId(reminder.Key, out var id) && LegacyBuiltInProgramme.IsLegacyId(id))
            {
                reminders.Add(reminder);
                Note(id, null, null);
            }
        }

        var orphans = names.Select(n => new LegacyOrphanCourse(n.Key, n.Value.Name, n.Value.Color)).ToList();
        return new LegacyReferences(ids, orphans, reminders);
    }

    private async Task<int> RewriteAsync(int userId, UserSettingsEntity settings, LegacyReferences references,
        CourseIdMap map, CancellationToken ct)
    {
        var rewritten = 0;
        foreach (var oldId in references.Ids)
        {
            // Every referenced old id is in the map: the template covers its courses, and every
            // other one became an archived course of the copy.
            var newId = map.Map(oldId) ?? throw new InvalidOperationException($"No course for former id {oldId}.");
            rewritten += await _db.Sessions.IgnoreQueryFilters().Where(s => s.AuthUserId == userId && s.CourseId == oldId)
                .ExecuteUpdateAsync(u => u.SetProperty(s => s.CourseId, newId), ct);
            rewritten += await _db.Notes.IgnoreQueryFilters().Where(n => n.AuthUserId == userId && n.CourseId == oldId)
                .ExecuteUpdateAsync(u => u.SetProperty(n => n.CourseId, newId), ct);
            rewritten += await _db.CourseGoals.IgnoreQueryFilters().Where(g => g.AuthUserId == userId && g.CourseId == oldId)
                .ExecuteUpdateAsync(u => u.SetProperty(g => g.CourseId, newId), ct);
            rewritten += await _db.SessionTemplates.IgnoreQueryFilters().Where(t => t.AuthUserId == userId && t.CourseId == oldId)
                .ExecuteUpdateAsync(u => u.SetProperty(t => t.CourseId, newId), ct);
            rewritten += await _db.CourseResources.IgnoreQueryFilters().Where(r => r.AuthUserId == userId && r.CourseId == oldId)
                .ExecuteUpdateAsync(u => u.SetProperty(r => r.CourseId, newId), ct);
        }

        foreach (var reminder in references.Reminders)
        {
            CourseReminderKeys.TryParseCourseId(reminder.Key, out var oldId);
            reminder.Key = CourseReminderKeys.WithCourseId(reminder.Key, map.Map(oldId)!.Value);
            rewritten++;
        }

        // An empty stored selection meant the four default courses of the built-in programme - for
        // a user who still had it (one who hid it never saw that default).
        var selected = string.IsNullOrWhiteSpace(settings.SelectedCourseIds) && !settings.LegacyBuiltInProgramDismissed
            ? LegacyBuiltInProgramme.DefaultSelectedIds
            : CommaSeparatedIds.Parse(settings.SelectedCourseIds);
        settings.SelectedCourseIds = string.Join(",", map.MapList(selected, keepUnknown: true));
        settings.CompletedCourseIds = string.Join(",", map.MapList(CommaSeparatedIds.Parse(settings.CompletedCourseIds), keepUnknown: true));
        return rewritten;
    }

    // ── The queries (also checked for their Postgres translation in the tests) ──────────────────

    internal static IQueryable<StudySessionEntity> LegacySessions(StudyLifeDb db, int userId) =>
        db.Sessions.IgnoreQueryFilters().Where(s => s.AuthUserId == userId && s.CourseId > 0 && s.CourseId <= Offset);

    internal static IQueryable<CourseGoalEntity> LegacyGoals(StudyLifeDb db, int userId) =>
        db.CourseGoals.IgnoreQueryFilters().Where(g => g.AuthUserId == userId && g.CourseId > 0 && g.CourseId <= Offset);

    internal static IQueryable<SessionTemplateEntity> LegacyTemplates(StudyLifeDb db, int userId) =>
        db.SessionTemplates.IgnoreQueryFilters().Where(t => t.AuthUserId == userId && t.CourseId > 0 && t.CourseId <= Offset);

    internal static IQueryable<NoteEntity> LegacyNotes(StudyLifeDb db, int userId) =>
        db.Notes.IgnoreQueryFilters().Where(n => n.AuthUserId == userId && n.CourseId != null && n.CourseId > 0 && n.CourseId <= Offset);

    internal static IQueryable<CourseResourceEntity> LegacyResources(StudyLifeDb db, int userId) =>
        db.CourseResources.IgnoreQueryFilters().Where(r => r.AuthUserId == userId && r.CourseId > 0 && r.CourseId <= Offset);

    internal static IQueryable<SentReminderEntity> CourseReminders(StudyLifeDb db, int userId) =>
        db.SentReminders.IgnoreQueryFilters().Where(r => r.AuthUserId == userId
            && (r.Key.StartsWith(CourseReminderKeys.GoalPrefix)
                || r.Key.StartsWith(CourseReminderKeys.AlmostDonePrefix)
                || r.Key.StartsWith(CourseReminderKeys.InactivityPrefix)));

    /// <summary>Every reference to a former built-in course id the user still has, in every place
    /// one can live. Zero after a successful upgrade of the user.</summary>
    internal static async Task<int> CountLegacyReferencesAsync(StudyLifeDb db, int userId, CancellationToken ct = default)
    {
        var count = await LegacySessions(db, userId).CountAsync(ct)
            + await LegacyGoals(db, userId).CountAsync(ct)
            + await LegacyTemplates(db, userId).CountAsync(ct)
            + await LegacyNotes(db, userId).CountAsync(ct)
            + await LegacyResources(db, userId).CountAsync(ct);

        var settings = await db.Settings.IgnoreQueryFilters().AsNoTracking()
            .Where(s => s.AuthUserId == userId)
            .Select(s => new { s.SelectedCourseIds, s.CompletedCourseIds })
            .FirstOrDefaultAsync(ct);
        if (settings != null)
        {
            count += CommaSeparatedIds.Parse(settings.SelectedCourseIds).Count(LegacyBuiltInProgramme.IsLegacyId)
                + CommaSeparatedIds.Parse(settings.CompletedCourseIds).Count(LegacyBuiltInProgramme.IsLegacyId);
        }

        foreach (var key in await CourseReminders(db, userId).AsNoTracking().Select(r => r.Key).ToListAsync(ct))
        {
            if (CourseReminderKeys.TryParseCourseId(key, out var id) && LegacyBuiltInProgramme.IsLegacyId(id)) count++;
        }
        return count;
    }

    /// <summary>After the upgrade no new reference to an old id can be written (CourseResolver
    /// refuses them), but a previous release still running during a rolling update could have
    /// written one after its user was migrated. Such stragglers are only reported, never guessed at.</summary>
    private async Task WarnAboutStragglersAsync(CancellationToken ct)
    {
        var count = await _db.Sessions.IgnoreQueryFilters().CountAsync(s => s.CourseId > 0 && s.CourseId <= Offset, ct)
            + await _db.CourseGoals.IgnoreQueryFilters().CountAsync(g => g.CourseId > 0 && g.CourseId <= Offset, ct)
            + await _db.SessionTemplates.IgnoreQueryFilters().CountAsync(t => t.CourseId > 0 && t.CourseId <= Offset, ct)
            + await _db.Notes.IgnoreQueryFilters().CountAsync(n => n.CourseId != null && n.CourseId > 0 && n.CourseId <= Offset, ct)
            + await _db.CourseResources.IgnoreQueryFilters().CountAsync(r => r.CourseId > 0 && r.CourseId <= Offset, ct);
        if (count > 0)
        {
            _logger.LogWarning(
                "{Count} row(s) still reference former built-in course ids (1-{Offset}) although the upgrade is done - "
                + "written by the previous release during the rollout. They show no course; see docs/ARCHITECTURE.md, \"The one-time upgrade\"",
                count, Offset);
        }
    }
}
