// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using Microsoft.EntityFrameworkCore;
using StudyLife.Server.Data;
using StudyLife.Shared;

namespace StudyLife.Server.Services;

/// <summary>
/// The /api/studyprograms domain operations: the switcher list (incl. the synthetic built-in
/// entry), the group-quota detail, the manual completion flag, creating a whole program in one
/// transaction, editing its structure (UpdateAsync), and deleting one with its groups and courses.
/// <see cref="StudyProgramsController"/> keeps only route binding and status-code mapping.
/// </summary>
public interface IStudyProgramService
{
    Task<List<StudyProgramSummaryDto>> GetSummariesAsync();
    Task<ServiceResult<StudyProgramDetailDto>> GetAsync(int id);
    Task<ServiceResult<StudyProgramSummaryDto>> SetCompletedAsync(int id, SetStudyProgramCompletedDto request);
    Task<ServiceResult<StudyProgramSummaryDto>> CreateAsync(CreateStudyProgramRequestDto request);
    Task<ServiceResult<StudyProgramStructureDto>> GetStructureAsync(int id);
    Task<ServiceResult<StudyProgramStructureDto>> UpdateAsync(int id, UpdateStudyProgramRequestDto request);
    Task<ServiceResult> DeleteAsync(int id);
}

public class StudyProgramService(
    StudyLifeDb db,
    SettingsCacheVersion settingsCacheVersion,
    SessionHistoryCacheVersion historyCacheVersion,
    WebhooksProxyClient webhooks,
    ICurrentUserAccessor currentUser) : IStudyProgramService
{
    public Task<List<StudyProgramSummaryDto>> GetSummariesAsync() => LoadSummariesAsync(db);

    /// <summary>
    /// Core of <see cref="GetSummariesAsync"/> - also reused by the summary endpoints
    /// (Dashboard/Report/Setup/Stats/Wrapped, all of which serve the same "GET /api/studyprograms"
    /// data the client's LoadDataAsync fetches), so the synthetic built-in entry stays defined in
    /// exactly one place instead of being copy-pasted at every call site. Static and taking the
    /// context explicitly because those call sites already hold their own <see cref="StudyLifeDb"/>
    /// and need nothing else this service injects.
    /// </summary>
    internal static async Task<List<StudyProgramSummaryDto>> LoadSummariesAsync(StudyLifeDb db)
    {
        var dismissed = await db.Settings.AsNoTracking()
            .Select(s => s.BuiltInProgramDismissed).FirstOrDefaultAsync();
        var result = new List<StudyProgramSummaryDto>();
        if (!dismissed)
            result.Add(new() { Id = null, Name = CourseCatalog.BuiltInProgramName, IsBuiltIn = true });
        var custom = await db.StudyPrograms.AsNoTracking()
            .OrderBy(p => p.CreatedAt)
            .Select(p => new StudyProgramSummaryDto { Id = p.Id, Name = p.Name, IsBuiltIn = false, IsCompleted = p.IsCompleted, Version = p.Version })
            .ToListAsync();
        result.AddRange(custom);
        return result;
    }

    public async Task<ServiceResult<StudyProgramDetailDto>> GetAsync(int id)
    {
        var program = await db.StudyPrograms.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id);
        if (program == null) return ServiceResult<StudyProgramDetailDto>.NotFound();
        return ServiceResult<StudyProgramDetailDto>.Success(new StudyProgramDetailDto
        {
            Id = program.Id,
            Name = program.Name,
            Version = program.Version,
            GroupEctsQuotas = await StudyProgramCatalog.LoadGroupQuotasAsync(db, id),
        });
    }

    /// <summary>
    /// Sets/removes the purely MANUAL completion flag of a custom study program. No
    /// automation: the flag is only ever changed through here, never, e.g., at 100% ECTS.
    /// The built-in study program has no DB row and therefore cannot be marked (404).
    /// </summary>
    public async Task<ServiceResult<StudyProgramSummaryDto>> SetCompletedAsync(int id, SetStudyProgramCompletedDto request)
    {
        var program = await db.StudyPrograms.FirstOrDefaultAsync(p => p.Id == id);
        if (program == null) return ServiceResult<StudyProgramSummaryDto>.NotFound();
        var wasCompleted = program.IsCompleted;
        program.IsCompleted = request.IsCompleted;
        await db.SaveChangesAsync();
        if (program.IsCompleted && !wasCompleted)
        {
            _ = webhooks.PublishEventAsync(currentUser.AuthUserId, WebhookEventTypes.StudyProgramCompleted,
                new { id = program.Id, name = program.Name }, CancellationToken.None);
        }
        return ServiceResult<StudyProgramSummaryDto>.Success(
            new StudyProgramSummaryDto { Id = program.Id, Name = program.Name, IsBuiltIn = false, IsCompleted = program.IsCompleted, Version = program.Version });
    }

    /// <summary>
    /// Deletes a custom study program along with its elective groups and courses. The
    /// built-in study program has no DB row and therefore cannot be deleted (the route only
    /// matches int ids anyway, "no program" is never reached through here). Refuses (400) to
    /// delete a user's LAST remaining custom program once they've dismissed the built-in one
    /// (SettingsService.DismissBuiltInProgramAsync) - with no built-in fallback left either,
    /// that would leave ActiveStudyProgramId pointing at nothing.
    ///
    /// Deliberately NOT deleted along with it: CourseGoalEntity (grades/deadlines) and
    /// StudySessionEntity (study sessions) - both reference courses only via a bare int
    /// CourseId without an FK (see StudyLifeDb.cs), and the value the client sends for that
    /// is the externally shifted CourseDto.Id (StudyProgramCatalog.CustomCourseIdOffset +
    /// CustomCourseEntity.Id), not the raw CustomCourseEntity.Id. There is no place anywhere
    /// in the codebase yet that deletes a single course while goals/sessions for it remain -
    /// deleting a program is the first such case. All existing consumers of these ids
    /// (CourseCatalog.CalcEctsEarned &amp; co.) iterate over the current course catalog and simply
    /// don't look up referenced but no-longer-existing courses (HashSet.Contains pattern) -
    /// orphaned goals/sessions of a deleted program are thereby quietly ignored everywhere
    /// missing courses are already tolerated today, instead of throwing an error. Explicitly
    /// deleting them as well would also silently destroy notes/history that the user doesn't
    /// expect to lose separately from deleting the program - when in doubt, data deletion
    /// stays minimally invasive.
    /// </summary>
    public async Task<ServiceResult> DeleteAsync(int id)
    {
        var program = await db.StudyPrograms.FirstOrDefaultAsync(p => p.Id == id);
        if (program == null) return ServiceResult.NotFound();
        var programId = program.Id;
        var programName = program.Name;

        // With the built-in program dismissed (SettingsService.DismissBuiltInProgramAsync), this
        // user has no other fallback - refuse to delete their last remaining program so
        // ActiveStudyProgramId is never left pointing at nothing.
        var settings = await db.Settings.FirstOrDefaultAsync();
        if (settings?.BuiltInProgramDismissed == true
            && !await db.StudyPrograms.AnyAsync(p => p.Id != id))
            return ServiceResult.Invalid("Cannot delete your only study program while the default template is hidden.");

        await using var transaction = await db.Database.BeginTransactionAsync();

        // Courses first, then groups, then the program itself - no navigation properties/
        // cascade-delete configuration in this codebase's style (see CreateAsync below), so
        // manually in the correct order of referential dependency.
        var courses = await db.CustomCourses.Where(c => c.StudyProgramId == id).ToListAsync();
        db.CustomCourses.RemoveRange(courses);
        await db.SaveChangesAsync();

        var groups = await db.CourseGroups.Where(g => g.StudyProgramId == id).ToListAsync();
        db.CourseGroups.RemoveRange(groups);
        await db.SaveChangesAsync();

        db.StudyPrograms.Remove(program);
        await db.SaveChangesAsync();

        // If the deleted program was active, the selection falls back to the built-in study
        // program (ActiveStudyProgramId == null) - otherwise the client would point to a
        // program that no longer exists.
        if (settings != null && settings.ActiveStudyProgramId == id)
        {
            settings.ActiveStudyProgramId = null;
            await db.SaveChangesAsync();
            // SettingsService/SettingsController.Get() caches for 15s via SettingsCacheVersion - without this
            // bump, a client polling shortly after the deletion would still see the old (now
            // invalid) ActiveStudyProgramId.
            await settingsCacheVersion.BumpAsync(currentUser.AuthUserId);
        }

        await transaction.CommitAsync();
        _ = webhooks.PublishEventAsync(currentUser.AuthUserId, WebhookEventTypes.StudyProgramDeleted,
            new { id = programId, name = programName }, CancellationToken.None);
        return ServiceResult.Success();
    }

    public async Task<ServiceResult<StudyProgramSummaryDto>> CreateAsync(CreateStudyProgramRequestDto request)
    {
        if (StudyProgramRules.Validate(request.Name, request.Groups, request.Courses) is { } violation)
            return ServiceResult<StudyProgramSummaryDto>.Invalid(violation.Message);

        var name = StudyProgramRules.NormalizeName(request.Name);
        var groups = request.Groups ?? new List<CreateStudyProgramGroupDto>();

        // Program → groups → courses in one transaction, because the children's FK ids
        // are only known after the respective SaveChanges (codebase style: no navigation
        // properties, only bare int FKs).
        await using var transaction = await db.Database.BeginTransactionAsync();

        var program = new StudyProgramEntity { Name = name, CreatedAt = DateTime.UtcNow };
        db.StudyPrograms.Add(program);
        await db.SaveChangesAsync();

        var groupEntities = groups.Select(g => new CourseGroupEntity
        {
            StudyProgramId = program.Id,
            Name = g.Name.Trim(),
            EctsQuota = g.EctsQuota,
        }).ToList();
        db.CourseGroups.AddRange(groupEntities);
        await db.SaveChangesAsync();

        var groupIdsByName = groupEntities.ToDictionary(g => g.Name, g => g.Id, StringComparer.OrdinalIgnoreCase);
        db.CustomCourses.AddRange(request.Courses.Select(c => new CustomCourseEntity
        {
            StudyProgramId = program.Id,
            Semester = c.Semester,
            Name = StudyProgramRules.NormalizeName(c.Name),
            Code = StudyProgramRules.NormalizeCode(c.Code),
            Color = StudyProgramRules.NormalizeColor(c.Color),
            Icon = StudyProgramRules.NormalizeIcon(c.Icon),
            Ects = c.Ects,
            CourseGroupId = string.IsNullOrWhiteSpace(c.Group) ? null : groupIdsByName[c.Group.Trim()],
            Topics = StudyProgramRules.NormalizeTopics(c.Topics),
        }));
        await db.SaveChangesAsync();
        await transaction.CommitAsync();

        _ = webhooks.PublishEventAsync(currentUser.AuthUserId, WebhookEventTypes.StudyProgramCreated,
            new { id = program.Id, name = program.Name }, CancellationToken.None);
        return ServiceResult<StudyProgramSummaryDto>.Success(
            new StudyProgramSummaryDto { Id = program.Id, Name = program.Name, IsBuiltIn = false, Version = program.Version });
    }

    public async Task<ServiceResult<StudyProgramStructureDto>> GetStructureAsync(int id)
    {
        var program = await db.StudyPrograms.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id);
        return program == null
            ? ServiceResult<StudyProgramStructureDto>.NotFound()
            : ServiceResult<StudyProgramStructureDto>.Success(await LoadStructureAsync(program));
    }

    /// <summary>
    /// Replaces the structure of a custom programme with the one in the request, in one
    /// transaction. Groups and courses are matched by id, so ids never change and everything that
    /// references a course (sessions, goals, notes, templates, resources, the selected/completed
    /// course lists) stays attached. An edit never deletes: an active course missing from the
    /// request is a 400 (archiving and deleting are separate operations); an ARCHIVED course may be
    /// left out (it stays exactly as it is, only a group that is removed is unlinked from it) or
    /// listed (then it is edited like any other, its ArchivedAt untouched). A removed group must
    /// not be referenced by a course of the request. The programme's Version is the precondition:
    /// required (400 without), 409 with the current structure when stale.
    ///
    /// Side effects, deliberately: a renamed or recoloured course gets its CourseName/CourseColor
    /// rewritten on every row that copies them (sessions, course goals, session templates), so the
    /// calendar feed and every list show the new name - this replaces the former "history is frozen
    /// at creation" rule for custom courses. A renamed topic moves its tick in the course's goal
    /// (CompletedTopics is a list of topic NAMES). Elective groups are matched by name at runtime
    /// (CourseDto.Group, the quota dictionary); both are read from the same rows on every load, so a
    /// group rename cannot make them disagree.
    /// </summary>
    public async Task<ServiceResult<StudyProgramStructureDto>> UpdateAsync(int id, UpdateStudyProgramRequestDto request)
    {
        var program = await db.StudyPrograms.FirstOrDefaultAsync(p => p.Id == id);
        if (program == null) return ServiceResult<StudyProgramStructureDto>.NotFound();

        if (StudyProgramRules.ValidateVersion(request.Version) is { } versionViolation)
            return ServiceResult<StudyProgramStructureDto>.Invalid(versionViolation.Message);
        if (request.Version != program.Version)
            return ServiceResult<StudyProgramStructureDto>.Conflict(await LoadStructureAsync(program));

        var groups = await db.CourseGroups.Where(g => g.StudyProgramId == id).ToListAsync();
        var courses = await db.CustomCourses.Where(c => c.StudyProgramId == id).ToListAsync();
        var coursesByPublicId = courses.ToDictionary(c => StudyProgramCatalog.CustomCourseIdOffset + c.Id);
        var baseline = new StudyProgramBaseline(
            groups.Select(g => g.Id).ToHashSet(),
            coursesByPublicId.ToDictionary(c => c.Key, c => new BaselineCourse(
                c.Value.Name, c.Value.ArchivedAt != null, StudyProgramRules.SplitTopics(c.Value.Topics).ToHashSet())));
        if (StudyProgramRules.ValidateUpdate(request, baseline) is { } violation)
            return ServiceResult<StudyProgramStructureDto>.Invalid(violation.Message);

        await using var transaction = await db.Database.BeginTransactionAsync();

        program.Name = StudyProgramRules.NormalizeName(request.Name);
        program.Version++;

        // Groups first: the courses need the ids of new ones.
        var groupsById = groups.ToDictionary(g => g.Id);
        var groupIdsByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var keptGroups = new List<(UpdateStudyProgramGroupDto Request, CourseGroupEntity Entity)>();
        foreach (var requested in request.Groups)
        {
            var entity = requested.Id is int groupId
                ? groupsById[groupId]
                : db.CourseGroups.Add(new CourseGroupEntity { StudyProgramId = id }).Entity;
            entity.Name = StudyProgramRules.NormalizeName(requested.Name);
            entity.EctsQuota = requested.EctsQuota;
            keptGroups.Add((requested, entity));
        }
        var removedGroupIds = groups.Where(g => request.Groups.All(r => r.Id != g.Id)).Select(g => g.Id).ToHashSet();
        db.CourseGroups.RemoveRange(groups.Where(g => removedGroupIds.Contains(g.Id)));
        await db.SaveChangesAsync();
        foreach (var (_, entity) in keptGroups) groupIdsByName[entity.Name] = entity.Id;

        var restyled = new List<(int CourseId, string Name, string Color)>();
        var topicRenames = new List<(int CourseId, Dictionary<string, string> Renames)>();
        var listedIds = new HashSet<int>();
        foreach (var requested in request.Courses)
        {
            var existing = requested.Id is int courseId ? coursesByPublicId[courseId] : null;
            var entity = existing ?? db.CustomCourses.Add(new CustomCourseEntity { StudyProgramId = id }).Entity;
            var name = StudyProgramRules.NormalizeName(requested.Name);
            var color = StudyProgramRules.NormalizeColor(requested.Color);
            if (existing != null)
            {
                listedIds.Add(existing.Id);
                var publicId = StudyProgramCatalog.CustomCourseIdOffset + existing.Id;
                if (existing.Name != name || existing.Color != color) restyled.Add((publicId, name, color));
                var renames = StudyProgramRules.TopicRenames(requested.Topics);
                if (renames.Count > 0) topicRenames.Add((publicId, renames));
            }
            entity.Semester = requested.Semester;
            entity.Name = name;
            entity.Code = StudyProgramRules.NormalizeCode(requested.Code);
            entity.Color = color;
            entity.Icon = StudyProgramRules.NormalizeIcon(requested.Icon);
            entity.Ects = requested.Ects;
            entity.CourseGroupId = string.IsNullOrWhiteSpace(requested.Group) ? null : groupIdsByName[requested.Group.Trim()];
            entity.Topics = StudyProgramRules.NormalizeTopics(requested.Topics.Select(t => t.Name));
        }
        // Archived courses left out of the request keep everything but a group that is now gone.
        foreach (var left in courses.Where(c => !listedIds.Contains(c.Id) && c.CourseGroupId is int g && removedGroupIds.Contains(g)))
            left.CourseGroupId = null;
        await db.SaveChangesAsync();

        // Every row that copies a course's name/colour follows the rename (no FK ties them, see
        // StudyLifeDb): sessions (also the ICS feed's SUMMARY), goals, session templates.
        foreach (var (courseId, name, color) in restyled)
        {
            await db.Sessions.Where(s => s.CourseId == courseId)
                .ExecuteUpdateAsync(u => u.SetProperty(s => s.CourseName, name).SetProperty(s => s.CourseColor, color));
            await db.CourseGoals.Where(g => g.CourseId == courseId)
                .ExecuteUpdateAsync(u => u.SetProperty(g => g.CourseName, name));
            await db.SessionTemplates.Where(t => t.CourseId == courseId)
                .ExecuteUpdateAsync(u => u.SetProperty(t => t.CourseName, name).SetProperty(t => t.CourseColor, color));
        }
        foreach (var (courseId, renames) in topicRenames)
        {
            var goal = await db.CourseGoals.FirstOrDefaultAsync(g => g.CourseId == courseId);
            if (goal != null) goal.CompletedTopics = StudyProgramRules.RenameCompletedTopics(goal.CompletedTopics, renames);
        }
        await db.SaveChangesAsync();
        await transaction.CommitAsync();

        // The course list is keyed by Version (already new); the settings copy of a client carries
        // the programme list, and a renamed course changes what the cached session lists and the
        // reports built from them show.
        await settingsCacheVersion.BumpAsync(currentUser.AuthUserId);
        if (restyled.Count > 0) await historyCacheVersion.BumpAsync(currentUser.AuthUserId);

        _ = webhooks.PublishEventAsync(currentUser.AuthUserId, WebhookEventTypes.StudyProgramUpdated,
            new { id = program.Id, name = program.Name, version = program.Version }, CancellationToken.None);
        return ServiceResult<StudyProgramStructureDto>.Success(await LoadStructureAsync(program));
    }

    private async Task<StudyProgramStructureDto> LoadStructureAsync(StudyProgramEntity program)
    {
        var groups = await db.CourseGroups.AsNoTracking()
            .Where(g => g.StudyProgramId == program.Id).OrderBy(g => g.Id).ToListAsync();
        var courses = await db.CustomCourses.AsNoTracking()
            .Where(c => c.StudyProgramId == program.Id).OrderBy(c => c.Semester).ThenBy(c => c.Id).ToListAsync();
        var groupNames = groups.ToDictionary(g => g.Id, g => g.Name);
        return new StudyProgramStructureDto
        {
            Id = program.Id,
            Name = program.Name,
            Version = program.Version,
            Groups = groups.Select(g => new StudyProgramStructureGroupDto { Id = g.Id, Name = g.Name, EctsQuota = g.EctsQuota }).ToList(),
            Courses = courses.Select(c =>
            {
                var dto = StudyProgramCatalog.ToCourseDto(c, groupNames);
                return new StudyProgramStructureCourseDto
                {
                    Id = dto.Id,
                    Semester = dto.Semester,
                    Name = dto.Name,
                    Code = dto.Code,
                    Color = dto.Color,
                    Icon = dto.Icon,
                    Ects = dto.Ects,
                    Group = dto.Group,
                    Topics = dto.Topics,
                    ArchivedAt = c.ArchivedAt,
                };
            }).ToList(),
        };
    }
}
