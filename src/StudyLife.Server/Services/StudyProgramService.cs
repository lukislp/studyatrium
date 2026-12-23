// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using Microsoft.EntityFrameworkCore;
using StudyLife.Server.Data;
using StudyLife.Shared;
using StudyLife.Shared.Grading;

namespace StudyLife.Server.Services;

/// <summary>
/// The /api/studyprograms domain operations: the switcher list, the group-quota detail, the manual
/// completion flag, creating a whole program in one transaction (by hand or from a template),
/// editing its structure (UpdateAsync), and deleting one with its groups and courses.
/// <see cref="StudyProgramsController"/> keeps only route binding and status-code mapping.
/// </summary>
public interface IStudyProgramService
{
    Task<List<StudyProgramSummaryDto>> GetSummariesAsync();
    Task<ServiceResult<StudyProgramDetailDto>> GetAsync(int id);
    Task<ServiceResult<StudyProgramSummaryDto>> SetCompletedAsync(int id, SetStudyProgramCompletedDto request);
    Task<ServiceResult<StudyProgramSummaryDto>> CreateAsync(CreateStudyProgramRequestDto request);
    /// <summary>The templates "start from template" offers (<see cref="StudyProgramTemplates"/>).</summary>
    List<StudyProgramTemplateDto> GetTemplates();
    /// <summary>Makes the caller's own copy of a template: an ordinary programme, created through the
    /// same path and validation as <see cref="CreateAsync"/>. 404 for an unknown template key.</summary>
    Task<ServiceResult<StudyProgramSummaryDto>> CreateFromTemplateAsync(CreateStudyProgramFromTemplateRequestDto request);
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
    /// data the client's LoadDataAsync fetches), so the list stays defined in exactly one place.
    /// Static and taking the context explicitly because those call sites already hold their own
    /// <see cref="StudyLifeDb"/> and need nothing else this service injects. Oldest first.
    /// </summary>
    internal static Task<List<StudyProgramSummaryDto>> LoadSummariesAsync(StudyLifeDb db) =>
        db.StudyPrograms.AsNoTracking()
            .OrderBy(p => p.CreatedAt).ThenBy(p => p.Id)
            .Select(p => new StudyProgramSummaryDto { Id = p.Id, Name = p.Name, IsCompleted = p.IsCompleted, Version = p.Version })
            .ToListAsync();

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
            GradingScheme = GradingSchemeStore.ReadScheme(program.GradingSchemeJson),
        });
    }

    /// <summary>
    /// Sets/removes the purely MANUAL completion flag of a study program. No
    /// automation: the flag is only ever changed through here, never, e.g., at 100% ECTS.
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
            new StudyProgramSummaryDto { Id = program.Id, Name = program.Name, IsCompleted = program.IsCompleted, Version = program.Version });
    }

    /// <summary>
    /// Deletes a study program along with its elective groups and courses - any programme, also the
    /// user's last one (the user is then back in the empty state with no programme, from which they
    /// create one or start from a template again). When the deleted programme was the active one,
    /// the oldest remaining programme becomes active, or none when it was the last.
    ///
    /// Deliberately NOT deleted along with it: CourseGoalEntity (grades/deadlines) and
    /// StudySessionEntity (study sessions) - both reference courses only via a bare int
    /// CourseId without an FK (see StudyLifeDb.cs), and the value the client sends for that
    /// is the externally shifted CourseDto.Id (StudyProgramCatalog.ToPublicId of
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
        var settings = await db.Settings.FirstOrDefaultAsync();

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

        // If the deleted program was active, the selection moves to the oldest remaining one (none
        // when it was the last) - otherwise the client would point to a program that no longer
        // exists.
        if (settings != null && settings.ActiveStudyProgramId == id)
        {
            settings.ActiveStudyProgramId = await db.StudyPrograms.AsNoTracking()
                .OrderBy(p => p.CreatedAt).ThenBy(p => p.Id)
                .Select(p => (int?)p.Id).FirstOrDefaultAsync();
            settings.Version++;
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
        if (request.GradingScheme is { } scheme && GradingSchemeRules.Validate(scheme) is { Count: > 0 } schemeErrors)
        {
            return ServiceResult<StudyProgramSummaryDto>.InvalidProblem(GradingSchemeStore.SchemeProblem(
                schemeErrors.Select(e => GradingSchemeStore.ToValidationError(e, "gradingScheme."))));
        }

        // Program → groups → courses in one transaction (StudyProgramWriter).
        await using var transaction = await db.Database.BeginTransactionAsync();
        var stored = await StudyProgramWriter.InsertAsync(db, currentUser.AuthUserId, request, DateTime.UtcNow);
        await transaction.CommitAsync();

        var program = stored.Program;
        _ = webhooks.PublishEventAsync(currentUser.AuthUserId, WebhookEventTypes.StudyProgramCreated,
            new { id = program.Id, name = program.Name }, CancellationToken.None);
        return ServiceResult<StudyProgramSummaryDto>.Success(
            new StudyProgramSummaryDto { Id = program.Id, Name = program.Name, Version = program.Version });
    }

    public List<StudyProgramTemplateDto> GetTemplates() =>
        StudyProgramTemplates.All.Select(t => t.ToDto()).ToList();

    public Task<ServiceResult<StudyProgramSummaryDto>> CreateFromTemplateAsync(CreateStudyProgramFromTemplateRequestDto request) =>
        StudyProgramTemplates.Find(request.TemplateKey) is { } template
            ? CreateAsync(template.ToCreateRequest())
            : Task.FromResult(ServiceResult<StudyProgramSummaryDto>.NotFound());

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
        var coursesByPublicId = courses.ToDictionary(c => StudyProgramCatalog.ToPublicId(c.Id));
        var baseline = new StudyProgramBaseline(
            groups.Select(g => g.Id).ToHashSet(),
            coursesByPublicId.ToDictionary(c => c.Key, c => new BaselineCourse(
                c.Value.Name, c.Value.ArchivedAt != null, StudyProgramRules.SplitTopics(c.Value.Topics).ToHashSet())));
        if (StudyProgramRules.ValidateUpdate(request, baseline) is { } violation)
            return ServiceResult<StudyProgramStructureDto>.Invalid(violation.Message);
        if (ValidateGrading(request) is { } gradingProblem)
            return ServiceResult<StudyProgramStructureDto>.InvalidProblem(gradingProblem);
        if (await FindScoresOutOfScaleAsync(program, request, courses) is { } scoresProblem)
            return ServiceResult<StudyProgramStructureDto>.InvalidProblem(scoresProblem);

        await using var transaction = await db.Database.BeginTransactionAsync();

        program.Name = StudyProgramRules.NormalizeName(request.Name);
        program.Version++;
        // Absent = unchanged (see UpdateStudyProgramRequestDto.GradingScheme).
        if (request.GradingScheme is { } gradingScheme) program.GradingSchemeJson = GradingSchemeStore.Serialize(gradingScheme);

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
                var publicId = StudyProgramCatalog.ToPublicId(existing.Id);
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
            var merged = CourseGradingOverride.Merge(
                GradingSchemeStore.ReadOverride(entity.GradingOverrideJson),
                requested.ScaleOverride, requested.PassRuleOverride, requested.ClearGradingOverride);
            entity.GradingOverrideJson = GradingSchemeStore.Serialize(merged.Scale, merged.PassRule);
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

    private Task<StudyProgramStructureDto> LoadStructureAsync(StudyProgramEntity program) =>
        StudyProgramCatalog.LoadStructureAsync(db, program);

    /// <summary>The grading parts of an edit against the pure rules (StudyLife.Shared.Grading): the
    /// scheme when one is sent, and every course's scale/pass-rule override. All errors at once, each
    /// with the field it is about ("gradingScheme.passMark", "courses[2].scaleOverride.passMark").</summary>
    private static ValidationProblem? ValidateGrading(UpdateStudyProgramRequestDto request)
    {
        var errors = new List<ValidationError>();
        if (request.GradingScheme is { } scheme)
            errors.AddRange(GradingSchemeRules.Validate(scheme).Select(e => GradingSchemeStore.ToValidationError(e, "gradingScheme.")));
        for (var i = 0; i < request.Courses.Count; i++)
        {
            var course = request.Courses[i];
            errors.AddRange(CourseGradingOverrideRules.Validate(course.ScaleOverride, course.PassRuleOverride)
                .Select(e => GradingSchemeStore.ToValidationError(e, $"courses[{i}].")));
        }
        return errors.Count == 0 ? null : GradingSchemeStore.SchemeProblem(errors);
    }

    /// <summary>
    /// An edit may not leave stored values outside the scale that will apply to their course (the
    /// new programme scheme, or the course's own override): a 0-100 assessment score is no valid
    /// German grade, and neither is a stored final grade (CourseGoal.Grade, a German 1.3 would count
    /// as 1.3 % on a percentage scale). Checked per course of the programme against what it will be
    /// after the edit (a course left out of the request keeps its stored override). The answer is the
    /// same refusal for both, one coded error per course and kind (<c>assessment-score-out-of-scale</c>,
    /// <c>final-grade-out-of-scale</c>); the user corrects the values first, then changes the scale.
    /// Null = nothing is violated.
    /// </summary>
    private async Task<ValidationProblem?> FindScoresOutOfScaleAsync(
        StudyProgramEntity program, UpdateStudyProgramRequestDto request, List<CustomCourseEntity> courses)
    {
        var courseIds = courses.Select(c => StudyProgramCatalog.ToPublicId(c.Id)).ToList();
        var scored = await db.Assessments.AsNoTracking()
            .Where(a => a.Score != null && courseIds.Contains(a.CourseId))
            .Select(a => new { a.CourseId, a.Score })
            .ToListAsync();
        var graded = await db.CourseGoals.AsNoTracking()
            .Where(g => g.Grade != null && courseIds.Contains(g.CourseId))
            .Select(g => new { g.CourseId, g.Grade })
            .ToListAsync();
        if (scored.Count == 0 && graded.Count == 0) return null;

        var programmeScheme = request.GradingScheme ?? GradingSchemeStore.ReadScheme(program.GradingSchemeJson);
        var requested = request.Courses.Where(c => c.Id != null).ToDictionary(c => c.Id!.Value);
        var errors = new List<ValidationError>();
        foreach (var course in courses)
        {
            var publicId = StudyProgramCatalog.ToPublicId(course.Id);
            var scheme = requested.TryGetValue(publicId, out var r)
                ? CourseGradingOverride.Merge(GradingSchemeStore.ReadOverride(course.GradingOverrideJson),
                    r.ScaleOverride, r.PassRuleOverride, r.ClearGradingOverride).ApplyTo(programmeScheme)
                : (GradingSchemeStore.ReadOverride(course.GradingOverrideJson)?.ApplyTo(programmeScheme) ?? programmeScheme);
            if (scored.Any(a => a.CourseId == publicId && !scheme.Scale.IsValidValue(a.Score!.Value)))
                errors.Add(new ValidationError(GradingSchemeStore.ScoreOutOfScaleErrorCode, $"courses.{publicId}"));
            if (graded.Any(g => g.CourseId == publicId && !scheme.Scale.IsValidValue(g.Grade!.Value)))
                errors.Add(new ValidationError(GradingSchemeStore.FinalGradeOutOfScaleErrorCode, $"courses.{publicId}"));
        }
        return errors.Count == 0 ? null : new ValidationProblem(GradingSchemeStore.ScoresOutOfScaleProblemType, errors);
    }
}
