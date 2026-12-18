// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using Microsoft.EntityFrameworkCore;
using StudyLife.Server.Data;
using StudyLife.Shared;
using StudyLife.Shared.Grading;

namespace StudyLife.Server.Services;

/// <summary>
/// The assessments of a course: its groups ("Quizzes") and the assessments (an exam, a quiz, a lab
/// report) a course grade is built from. Every operation is addressed by the public course id
/// (CourseDto.Id); a course that does not exist for the caller (unknown, an id of the former built-in
/// programme, or another user's - indistinguishable through the global query filters) is a 404.
/// The domain rules (names, weights, "a score must be a value of the course's effective scale")
/// live in <see cref="AssessmentRules"/> in StudyLife.Shared; this service supplies what they cannot
/// know (the effective scale, the counts, whether a group belongs to the course) and persists.
/// <see cref="AssessmentsController"/> keeps only route binding and status-code mapping.
/// A rejected request answers 400 with the coded problem of <see cref="GradingSchemeStore.AssessmentProblemType"/>.
/// Archiving a course keeps its assessments readable and editable; only NEW ones are refused for an
/// archived course (like every other new link to it). Deleting the course removes them
/// (<see cref="CourseDataCascade"/>).
/// </summary>
public interface IAssessmentService
{
    Task<ServiceResult<CourseAssessmentsDto>> GetAsync(int courseId);
    Task<ServiceResult<AssessmentGroupDto>> CreateGroupAsync(int courseId, AssessmentGroupRequestDto request);
    Task<ServiceResult<AssessmentGroupDto>> UpdateGroupAsync(int courseId, int groupId, AssessmentGroupRequestDto request);
    /// <summary>Deletes a group. Its assessments are moved to the top level, or deleted with it when
    /// <paramref name="deleteAssessments"/> is set.</summary>
    Task<ServiceResult> DeleteGroupAsync(int courseId, int groupId, bool deleteAssessments);
    Task<ServiceResult<AssessmentDto>> CreateAsync(int courseId, AssessmentRequestDto request);
    Task<ServiceResult<AssessmentDto>> UpdateAsync(int courseId, int assessmentId, AssessmentRequestDto request);
    Task<ServiceResult> DeleteAsync(int courseId, int assessmentId);
}

public class AssessmentService(
    StudyLifeDb db,
    ICurrentUserAccessor currentUser,
    SettingsCacheVersion settingsCacheVersion) : IAssessmentService
{
    public async Task<ServiceResult<CourseAssessmentsDto>> GetAsync(int courseId)
    {
        if (await FindCourseAsync(courseId) is null) return ServiceResult<CourseAssessmentsDto>.NotFound();
        var groups = await db.AssessmentGroups.AsNoTracking()
            .Where(g => g.CourseId == courseId).OrderBy(g => g.SortOrder).ThenBy(g => g.Id).ToListAsync();
        var assessments = await db.Assessments.AsNoTracking()
            .Where(a => a.CourseId == courseId).OrderBy(a => a.SortOrder).ThenBy(a => a.Id).ToListAsync();
        return ServiceResult<CourseAssessmentsDto>.Success(new CourseAssessmentsDto
        {
            CourseId = courseId,
            Groups = groups.Select(ToDto).ToList(),
            Assessments = assessments.Select(ToDto).ToList(),
        });
    }

    // ── Groups ───────────────────────────────────────────────────────────────────────────────

    public async Task<ServiceResult<AssessmentGroupDto>> CreateGroupAsync(int courseId, AssessmentGroupRequestDto request)
    {
        if (await FindCourseAsync(courseId) is not { } found) return ServiceResult<AssessmentGroupDto>.NotFound();
        if (found.Course.ArchivedAt != null)
            return ServiceResult<AssessmentGroupDto>.Invalid(CourseValidationMessages.ArchivedCourseId(courseId));

        var errors = AssessmentRules.ValidateGroup(request.Name, request.Weight).ToList();
        if (await db.AssessmentGroups.CountAsync(g => g.CourseId == courseId) >= AssessmentRules.MaxGroupsPerCourse)
            errors.Add(new AssessmentError(AssessmentErrorCode.TooManyGroups, "courseId"));
        if (errors.Count > 0) return ServiceResult<AssessmentGroupDto>.InvalidProblem(GradingSchemeStore.AssessmentProblem(errors));

        var now = DateTime.UtcNow;
        var entity = new AssessmentGroupEntity
        {
            CourseId = courseId,
            Name = AssessmentRules.NormalizeName(request.Name),
            Weight = request.Weight,
            SortOrder = request.SortOrder ?? await NextGroupSortOrderAsync(courseId),
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.AssessmentGroups.Add(entity);
        await SaveAsync();
        return ServiceResult<AssessmentGroupDto>.Success(ToDto(entity));
    }

    public async Task<ServiceResult<AssessmentGroupDto>> UpdateGroupAsync(int courseId, int groupId, AssessmentGroupRequestDto request)
    {
        if (await FindCourseAsync(courseId) is null) return ServiceResult<AssessmentGroupDto>.NotFound();
        var entity = await db.AssessmentGroups.FirstOrDefaultAsync(g => g.Id == groupId && g.CourseId == courseId);
        if (entity == null) return ServiceResult<AssessmentGroupDto>.NotFound();

        var errors = AssessmentRules.ValidateGroup(request.Name, request.Weight);
        if (errors.Count > 0) return ServiceResult<AssessmentGroupDto>.InvalidProblem(GradingSchemeStore.AssessmentProblem(errors));

        entity.Name = AssessmentRules.NormalizeName(request.Name);
        entity.Weight = request.Weight;
        if (request.SortOrder is int sortOrder) entity.SortOrder = sortOrder;
        entity.UpdatedAt = DateTime.UtcNow;
        await SaveAsync();
        return ServiceResult<AssessmentGroupDto>.Success(ToDto(entity));
    }

    public async Task<ServiceResult> DeleteGroupAsync(int courseId, int groupId, bool deleteAssessments)
    {
        if (await FindCourseAsync(courseId) is null) return ServiceResult.NotFound();
        var entity = await db.AssessmentGroups.FirstOrDefaultAsync(g => g.Id == groupId && g.CourseId == courseId);
        if (entity == null) return ServiceResult.NotFound();

        await using var transaction = await db.Database.BeginTransactionAsync();
        var members = db.Assessments.Where(a => a.CourseId == courseId && a.GroupId == groupId);
        if (deleteAssessments) await members.ExecuteDeleteAsync();
        else await members.ExecuteUpdateAsync(u => u.SetProperty(a => a.GroupId, (int?)null));
        db.AssessmentGroups.Remove(entity);
        await SaveAsync();
        await transaction.CommitAsync();
        return ServiceResult.Success();
    }

    // ── Assessments ──────────────────────────────────────────────────────────────────────────

    public async Task<ServiceResult<AssessmentDto>> CreateAsync(int courseId, AssessmentRequestDto request)
    {
        if (await FindCourseAsync(courseId) is not { } found) return ServiceResult<AssessmentDto>.NotFound();
        if (found.Course.ArchivedAt != null)
            return ServiceResult<AssessmentDto>.Invalid(CourseValidationMessages.ArchivedCourseId(courseId));

        var errors = await ValidateAsync(courseId, request, found.Scheme.Scale);
        if (await db.Assessments.CountAsync(a => a.CourseId == courseId) >= AssessmentRules.MaxAssessmentsPerCourse)
            errors.Add(new AssessmentError(AssessmentErrorCode.TooManyAssessments, "courseId"));
        if (errors.Count > 0) return ServiceResult<AssessmentDto>.InvalidProblem(GradingSchemeStore.AssessmentProblem(errors));

        var now = DateTime.UtcNow;
        var entity = new AssessmentEntity
        {
            CourseId = courseId,
            SortOrder = request.SortOrder ?? await NextAssessmentSortOrderAsync(courseId),
            CreatedAt = now,
        };
        Apply(entity, request, now);
        db.Assessments.Add(entity);
        await SaveAsync();
        return ServiceResult<AssessmentDto>.Success(ToDto(entity));
    }

    public async Task<ServiceResult<AssessmentDto>> UpdateAsync(int courseId, int assessmentId, AssessmentRequestDto request)
    {
        if (await FindCourseAsync(courseId) is not { } found) return ServiceResult<AssessmentDto>.NotFound();
        var entity = await db.Assessments.FirstOrDefaultAsync(a => a.Id == assessmentId && a.CourseId == courseId);
        if (entity == null) return ServiceResult<AssessmentDto>.NotFound();

        var errors = await ValidateAsync(courseId, request, found.Scheme.Scale);
        if (errors.Count > 0) return ServiceResult<AssessmentDto>.InvalidProblem(GradingSchemeStore.AssessmentProblem(errors));

        Apply(entity, request, DateTime.UtcNow);
        if (request.SortOrder is int sortOrder) entity.SortOrder = sortOrder;
        await SaveAsync();
        return ServiceResult<AssessmentDto>.Success(ToDto(entity));
    }

    public async Task<ServiceResult> DeleteAsync(int courseId, int assessmentId)
    {
        if (await FindCourseAsync(courseId) is null) return ServiceResult.NotFound();
        var entity = await db.Assessments.FirstOrDefaultAsync(a => a.Id == assessmentId && a.CourseId == courseId);
        if (entity == null) return ServiceResult.NotFound();
        db.Assessments.Remove(entity);
        await SaveAsync();
        return ServiceResult.Success();
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Saves and bumps the settings cache version: assessments feed the grades of the cached summary
    /// endpoints (metrics, dashboard, stats, report) but have no counter of their own, exactly like
    /// the course goals do (see CourseGoalService), so the next request recalculates instead of
    /// serving the old numbers until the TTL ends.
    /// </summary>
    private async Task SaveAsync()
    {
        await db.SaveChangesAsync();
        await settingsCacheVersion.BumpAsync(currentUser.AuthUserId);
    }

    /// <summary>The caller's course and the grading scheme that applies to it, or null when there is none for the caller.</summary>
    private async Task<(CustomCourseEntity Course, GradingScheme Scheme)?> FindCourseAsync(int courseId)
    {
        if (StudyProgramCatalog.ToStoredId(courseId) is not int rawId) return null;
        var course = await db.CustomCourses.AsNoTracking().FirstOrDefaultAsync(c => c.Id == rawId);
        if (course == null) return null;
        var programmeJson = await db.StudyPrograms.AsNoTracking()
            .Where(p => p.Id == course.StudyProgramId)
            .Select(p => p.GradingSchemeJson)
            .FirstOrDefaultAsync();
        return (course, GradingSchemeStore.Effective(programmeJson, course.GradingOverrideJson));
    }

    private async Task<List<AssessmentError>> ValidateAsync(int courseId, AssessmentRequestDto request, GradeScale scale)
    {
        var errors = AssessmentRules.ValidateAssessment(request.Name, request.Weight, request.Score, scale).ToList();
        if (request.GroupId is int groupId && !await db.AssessmentGroups.AnyAsync(g => g.Id == groupId && g.CourseId == courseId))
            errors.Add(new AssessmentError(AssessmentErrorCode.GroupNotInCourse, "groupId"));
        return errors;
    }

    private static void Apply(AssessmentEntity entity, AssessmentRequestDto request, DateTime now)
    {
        entity.GroupId = request.GroupId;
        entity.Name = AssessmentRules.NormalizeName(request.Name);
        entity.Weight = request.Weight;
        entity.Score = request.Score;
        entity.DueDate = request.DueDate?.Date;
        entity.UpdatedAt = now;
    }

    private async Task<int> NextGroupSortOrderAsync(int courseId) =>
        (await db.AssessmentGroups.Where(g => g.CourseId == courseId).Select(g => (int?)g.SortOrder).MaxAsync() ?? -1) + 1;

    private async Task<int> NextAssessmentSortOrderAsync(int courseId) =>
        (await db.Assessments.Where(a => a.CourseId == courseId).Select(a => (int?)a.SortOrder).MaxAsync() ?? -1) + 1;

    internal static AssessmentGroupDto ToDto(AssessmentGroupEntity e) => new()
    {
        Id = e.Id,
        CourseId = e.CourseId,
        Name = e.Name,
        Weight = e.Weight,
        SortOrder = e.SortOrder,
        CreatedAt = e.CreatedAt,
        UpdatedAt = e.UpdatedAt,
    };

    internal static AssessmentDto ToDto(AssessmentEntity e) => new()
    {
        Id = e.Id,
        CourseId = e.CourseId,
        GroupId = e.GroupId,
        Name = e.Name,
        Weight = e.Weight,
        Score = e.Score,
        DueDate = e.DueDate,
        SortOrder = e.SortOrder,
        CreatedAt = e.CreatedAt,
        UpdatedAt = e.UpdatedAt,
    };
}
