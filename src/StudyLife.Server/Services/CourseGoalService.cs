// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Globalization;
using Microsoft.EntityFrameworkCore;
using StudyLife.Server.Data;
using StudyLife.Shared;
using StudyLife.Shared.Grading;

namespace StudyLife.Server.Services;

/// <summary>
/// The /api/coursegoals domain operations: the upsert (PUT is the only write shape - the route's
/// courseId IS the goal's identity), the delete, and the settings-cache bump plus goal webhook
/// events both of them owe. <see cref="CourseGoalsController"/> keeps only route binding and
/// status-code mapping.
/// </summary>
public interface ICourseGoalService
{
    Task<List<CourseGoalDto>> GetAllAsync();
    Task<ServiceResult<CourseGoalDto>> SaveAsync(int courseId, CourseGoalDto dto);
    Task<ServiceResult> DeleteAsync(int courseId);
}

public class CourseGoalService(
    StudyLifeDb db,
    ICourseResolver courseResolver,
    WebhooksProxyClient webhooks,
    ICurrentUserAccessor currentUser,
    SettingsCacheVersion settingsCacheVersion,
    GradingContextLoader grading) : ICourseGoalService
{
    public async Task<List<CourseGoalDto>> GetAllAsync() =>
        await db.CourseGoals.AsNoTracking().Select(g => ToDto(g)).ToListAsync();

    public async Task<ServiceResult<CourseGoalDto>> SaveAsync(int courseId, CourseGoalDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.CourseName)) return ServiceResult<CourseGoalDto>.Invalid("CourseName must not be empty.");

        var entity = await db.CourseGoals.FirstOrDefaultAsync(g => g.CourseId == courseId);
        var isNew = entity == null;
        var wasCompletedBefore = entity?.CompletedAt != null;
        if (entity == null)
        {
            // Audit finding M2: a NEW goal binds a fresh CourseId, so it must resolve against
            // the user's full course universe (see CourseResolver) - CourseName is then derived
            // from the resolved course, not taken from the client. An UPDATE of an EXISTING
            // goal, below, never re-validates or re-derives: the route parameter IS the goal's
            // CourseId (there is no way to change it via this endpoint), so frozen-at-creation
            // semantics apply automatically - editing a goal of a since-deleted custom course
            // must keep working, and a later catalog rename must not rewrite it.
            var resolved = await courseResolver.ResolveForNewLinkAsync(courseId);
            if (resolved.Outcome != ServiceOutcome.Success) return ServiceResult<CourseGoalDto>.Invalid(resolved.Error!);

            entity = new CourseGoalEntity { CourseId = courseId, CourseName = resolved.Value!.Name };
        }

        if (dto.Grade is decimal grade)
        {
            // The final grade is a value of the course's own scale (its programme's scheme with the
            // course's override): 1.0-5.0 in a German programme, 0-100 in a UK one, 1-6 in a Swiss one.
            // An archived course still belongs to its programme and keeps its scale. A DELETED course
            // has none any more (its goal outlives it, see StudyProgramService.DeleteAsync): the goal
            // stays editable, but its grade can only be kept or cleared, never set to a new value that
            // nothing could check (guessing the German scale would let a 1.3 stand for a percentage).
            var scheme = await grading.LoadCourseSchemeAsync(courseId);
            if (scheme is null)
            {
                if (grade != entity.Grade) return ServiceResult<CourseGoalDto>.Invalid(GradeOfDeletedCourseMessage);
            }
            else if (!scheme.Scale.IsValidValue(grade))
            {
                return ServiceResult<CourseGoalDto>.Invalid(GradeOutOfScaleMessage(scheme.Scale));
            }
        }
        if (isNew) db.CourseGoals.Add(entity);
        entity.TargetDate = dto.TargetDate;
        entity.CompletionNote = dto.CompletionNote;
        entity.CompletedAt = dto.CompletedAt;
        entity.Grade = dto.Grade;
        entity.CompletedTopics = dto.CompletedTopics;
        entity.Tag = dto.Tag;
        await db.SaveChangesAsync();
        // Goals feed the cached metrics endpoints (average grade, upcoming goals, topic progress)
        // but have no counter of their own - bumping the settings version is what makes a goal
        // change visible on the next /api/metrics call instead of after the cache TTL.
        await settingsCacheVersion.BumpAsync(currentUser.AuthUserId);

        var payload = new { courseId = entity.CourseId, courseName = entity.CourseName };
        _ = webhooks.PublishEventAsync(currentUser.AuthUserId,
            isNew ? WebhookEventTypes.CourseGoalCreated : WebhookEventTypes.CourseGoalUpdated,
            payload, CancellationToken.None);
        if (entity.CompletedAt != null && !wasCompletedBefore)
        {
            _ = webhooks.PublishEventAsync(currentUser.AuthUserId, WebhookEventTypes.CourseGoalCompleted,
                payload, CancellationToken.None);
        }
        return ServiceResult<CourseGoalDto>.Success(ToDto(entity));
    }

    public async Task<ServiceResult> DeleteAsync(int courseId)
    {
        var entity = await db.CourseGoals.FirstOrDefaultAsync(g => g.CourseId == courseId);
        if (entity == null) return ServiceResult.NotFound();
        db.CourseGoals.Remove(entity);
        await db.SaveChangesAsync();
        // Goals feed the cached metrics endpoints (average grade, upcoming goals, topic progress)
        // but have no counter of their own - bumping the settings version is what makes a goal
        // change visible on the next /api/metrics call instead of after the cache TTL.
        await settingsCacheVersion.BumpAsync(currentUser.AuthUserId);
        _ = webhooks.PublishEventAsync(currentUser.AuthUserId, WebhookEventTypes.CourseGoalDeleted,
            new { courseId = entity.CourseId, courseName = entity.CourseName }, CancellationToken.None);
        return ServiceResult.Success();
    }

    /// <summary>The validation text of a new final grade for a goal whose course no longer exists.</summary>
    internal const string GradeOfDeletedCourseMessage = "The course no longer exists, so its grade scale is unknown: the grade can only be kept or removed.";

    /// <summary>The validation text of a final grade outside <paramref name="scale"/>, naming its valid values.</summary>
    internal static string GradeOutOfScaleMessage(GradeScale scale) =>
        scale.Kind == GradeScaleKind.PassFail
            ? "Grade must be 0 (not passed) or 1 (passed)."
            : string.Create(CultureInfo.InvariantCulture, $"Grade must be between {scale.Min} and {scale.Max}.");

    // internal instead of private: reused by BackupController (JSON export) and every summary
    // endpoint (Dashboard/Metrics/Report/Setup/Stats), so none of them has to duplicate the
    // same mapping again.
    internal static CourseGoalDto ToDto(CourseGoalEntity e) => new()
    {
        CourseId = e.CourseId,
        CourseName = e.CourseName,
        TargetDate = e.TargetDate,
        CompletionNote = e.CompletionNote,
        CompletedAt = e.CompletedAt,
        Grade = e.Grade,
        CompletedTopics = e.CompletedTopics,
        Tag = e.Tag,
    };
}
