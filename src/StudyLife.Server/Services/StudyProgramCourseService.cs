// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using Microsoft.EntityFrameworkCore;
using StudyLife.Server.Data;
using StudyLife.Shared;

namespace StudyLife.Server.Services;

/// <summary>
/// The three things that can happen to ONE saved course of a custom programme besides editing it
/// (that is <see cref="IStudyProgramService.UpdateAsync"/>): archive it (it keeps its history and
/// study time, but no longer counts for ECTS, forecast or grade average and takes no new work),
/// restore it, or delete it with everything that references it. Plus the impact preview that makes
/// the delete a choice. All four are addressed by programme id AND the course id the API uses
/// (CourseDto.Id), so a course of another programme or of the built-in catalog is a 404. Every write
/// bumps the programme's Version (a stale editor then gets a 409 on its next save, never overwrites
/// this) and answers with the new <see cref="StudyProgramStructureDto"/>.
/// </summary>
public interface IStudyProgramCourseService
{
    Task<ServiceResult<StudyProgramStructureDto>> ArchiveAsync(int programId, int courseId);
    Task<ServiceResult<StudyProgramStructureDto>> RestoreAsync(int programId, int courseId);
    Task<ServiceResult<StudyProgramCourseImpactDto>> GetImpactAsync(int programId, int courseId);
    Task<ServiceResult<StudyProgramStructureDto>> DeleteAsync(int programId, int courseId);
}

public class StudyProgramCourseService(
    StudyLifeDb db,
    SettingsCacheVersion settingsCacheVersion,
    SessionHistoryCacheVersion historyCacheVersion,
    WebhooksProxyClient webhooks,
    ICurrentUserAccessor currentUser) : IStudyProgramCourseService
{
    public Task<ServiceResult<StudyProgramStructureDto>> ArchiveAsync(int programId, int courseId) =>
        ChangeArchivedStateAsync(programId, courseId, archive: true);

    public Task<ServiceResult<StudyProgramStructureDto>> RestoreAsync(int programId, int courseId) =>
        ChangeArchivedStateAsync(programId, courseId, archive: false);

    /// <summary>Archive and restore are idempotent: asking for the state the course is in answers
    /// with the current structure and changes nothing (no version bump, no event).</summary>
    private async Task<ServiceResult<StudyProgramStructureDto>> ChangeArchivedStateAsync(int programId, int courseId, bool archive)
    {
        var found = await FindAsync(programId, courseId);
        if (found is not var (program, course)) return ServiceResult<StudyProgramStructureDto>.NotFound();

        if ((course.ArchivedAt != null) != archive)
        {
            course.ArchivedAt = archive ? DateTime.UtcNow : null;
            program.Version++;
            await db.SaveChangesAsync();
            await BumpCachesAsync();
            Publish(archive ? WebhookEventTypes.StudyProgramCourseArchived : WebhookEventTypes.StudyProgramCourseRestored,
                program, courseId, course.Name);
        }
        return ServiceResult<StudyProgramStructureDto>.Success(await StudyProgramCatalog.LoadStructureAsync(db, program));
    }

    public async Task<ServiceResult<StudyProgramCourseImpactDto>> GetImpactAsync(int programId, int courseId)
    {
        var found = await FindAsync(programId, courseId);
        if (found is not var (_, course)) return ServiceResult<StudyProgramCourseImpactDto>.NotFound();

        var impact = await CourseDataCascade.CountAsync(db, courseId);
        impact.Name = course.Name;
        impact.ArchivedAt = course.ArchivedAt;
        return ServiceResult<StudyProgramCourseImpactDto>.Success(impact);
    }

    /// <summary>
    /// Deletes the course and everything that references it (<see cref="CourseDataCascade"/>) in one
    /// transaction. A programme must keep at least one course (archived ones count), so the last one
    /// is refused with a 400 - archive it, or delete the programme.
    /// </summary>
    public async Task<ServiceResult<StudyProgramStructureDto>> DeleteAsync(int programId, int courseId)
    {
        var found = await FindAsync(programId, courseId);
        if (found is not var (program, course)) return ServiceResult<StudyProgramStructureDto>.NotFound();

        if (!await db.CustomCourses.AnyAsync(c => c.StudyProgramId == programId && c.Id != course.Id))
            return ServiceResult<StudyProgramStructureDto>.Invalid(
                "A study program needs at least one course: archive this one instead, or delete the whole program.");

        var name = course.Name;
        StudyProgramCourseImpactDto removed;
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            removed = await CourseDataCascade.DeleteAsync(db, courseId);
            db.CustomCourses.Remove(course);
            program.Version++;
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        }

        await BumpCachesAsync();
        _ = webhooks.PublishEventAsync(currentUser.AuthUserId, WebhookEventTypes.StudyProgramCourseDeleted,
            new { programId = program.Id, courseId, name, version = program.Version, removedItems = removed.Total },
            CancellationToken.None);
        return ServiceResult<StudyProgramStructureDto>.Success(await StudyProgramCatalog.LoadStructureAsync(db, program));
    }

    /// <summary>The programme and the course, when the course belongs to that programme. A built-in
    /// id (below the custom-course offset) can never match a stored course.</summary>
    private async Task<(StudyProgramEntity Program, CustomCourseEntity Course)?> FindAsync(int programId, int courseId)
    {
        if (courseId <= StudyProgramCatalog.CustomCourseIdOffset) return null;
        var program = await db.StudyPrograms.FirstOrDefaultAsync(p => p.Id == programId);
        if (program == null) return null;
        var rawId = courseId - StudyProgramCatalog.CustomCourseIdOffset;
        var course = await db.CustomCourses.FirstOrDefaultAsync(c => c.Id == rawId && c.StudyProgramId == programId);
        return course == null ? null : (program, course);
    }

    // The programme list (with its Version) rides on the settings cache; the cached session lists and
    // the reports built from them show course data (an archived course drops out of ECTS and the
    // averages, a deleted one takes its sessions with it).
    private async Task BumpCachesAsync()
    {
        await settingsCacheVersion.BumpAsync(currentUser.AuthUserId);
        await historyCacheVersion.BumpAsync(currentUser.AuthUserId);
    }

    private void Publish(string eventType, StudyProgramEntity program, int courseId, string name) =>
        _ = webhooks.PublishEventAsync(currentUser.AuthUserId, eventType,
            new { programId = program.Id, courseId, name, version = program.Version }, CancellationToken.None);
}
