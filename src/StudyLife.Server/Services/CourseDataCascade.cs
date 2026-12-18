// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using Microsoft.EntityFrameworkCore;
using StudyLife.Server.Data;
using StudyLife.Shared;

namespace StudyLife.Server.Services;

/// <summary>
/// Everything that hangs on one course, in ONE place: what deleting a course takes with it
/// (<see cref="DeleteAsync"/>) and what the confirmation dialog tells the user that is
/// (<see cref="CountAsync"/>), so the two can never disagree. Rows reference a course through a
/// bare CourseId in the shared id space (the shifted CourseDto.Id, 100000 + the stored id) with no
/// foreign key, so nothing cascades by itself; <see cref="ReferencingEntityTypes"/> names every entity
/// type that carries such a column, and a test walks the EF model to prove the list is complete - a
/// future table with a CourseId cannot be forgotten silently. The backup import
/// (<see cref="BackupDataService"/>) remaps the same set.
///
/// Besides the rows that carry the id, a delete also cleans up what points at them or at the
/// course: the notes' link to a deleted session, a timer that ran for one, the sent-reminder markers
/// of the goal and of the sessions, and the course's entry in the settings' selected/completed
/// lists. Notes of OTHER courses that merely pointed at a deleted session are kept (unlinked from
/// the session): they belong to their own course.
/// </summary>
public static class CourseDataCascade
{
    /// <summary>The entity types whose rows carry a <c>CourseId</c> and go with the course.</summary>
    public static readonly IReadOnlyList<Type> ReferencingEntityTypes = new[]
    {
        typeof(StudySessionEntity),
        typeof(NoteEntity),
        typeof(CourseGoalEntity),
        typeof(SessionTemplateEntity),
        typeof(CourseResourceEntity),
        typeof(AssessmentGroupEntity),
        typeof(AssessmentEntity),
    };

    /// <summary>Key prefix of the sent-reminder markers of a course goal ("coursegoal:{courseId}:reminder7d").</summary>
    internal static string GoalReminderPrefix(int courseId) => CourseReminderKeys.GoalPrefixOf(courseId);

    /// <summary>How many rows of each kind reference the course (the numbers of the impact preview).</summary>
    public static async Task<StudyProgramCourseImpactDto> CountAsync(StudyLifeDb db, int courseId)
    {
        var impact = new StudyProgramCourseImpactDto
        {
            CourseId = courseId,
            Sessions = await db.Sessions.CountAsync(s => s.CourseId == courseId),
            Notes = await db.Notes.CountAsync(n => n.CourseId == courseId),
            Goals = await db.CourseGoals.CountAsync(g => g.CourseId == courseId),
            HasGrade = await db.CourseGoals.AnyAsync(g => g.CourseId == courseId && g.Grade != null),
            SessionTemplates = await db.SessionTemplates.CountAsync(t => t.CourseId == courseId),
            Resources = await db.CourseResources.CountAsync(r => r.CourseId == courseId),
            Assessments = await db.Assessments.CountAsync(a => a.CourseId == courseId),
            AssessmentGroups = await db.AssessmentGroups.CountAsync(g => g.CourseId == courseId),
        };
        impact.Total = impact.Sessions + impact.Notes + impact.Goals + impact.SessionTemplates + impact.Resources
            + impact.Assessments + impact.AssessmentGroups;
        return impact;
    }

    /// <summary>
    /// Removes every row that references the course and cleans up what pointed at them. The caller
    /// owns the transaction (a half-deleted course must never be visible) and the stored course
    /// row itself. Returns what was removed. Settings are edited in memory and saved by the caller's
    /// <c>SaveChangesAsync</c>; everything else is executed directly.
    /// </summary>
    public static async Task<StudyProgramCourseImpactDto> DeleteAsync(StudyLifeDb db, int courseId)
    {
        var impact = await CountAsync(db, courseId);

        // Sessions first: what pointed at them (a note's link, a running timer, their reminder
        // markers) is cleaned up before they are gone.
        var sessionIds = await db.Sessions.Where(s => s.CourseId == courseId).Select(s => s.Id).ToListAsync();
        if (sessionIds.Count > 0)
        {
            await db.Notes.Where(n => n.SessionId != null && sessionIds.Contains(n.SessionId.Value))
                .ExecuteUpdateAsync(u => u.SetProperty(n => n.SessionId, (int?)null));
            await db.TimerState.Where(t => t.SessionId != null && sessionIds.Contains(t.SessionId.Value))
                .ExecuteUpdateAsync(u => u.SetProperty(t => t.SessionId, (int?)null));
            await DeleteSessionReminderMarkersAsync(db, sessionIds);
            await db.Sessions.Where(s => s.CourseId == courseId).ExecuteDeleteAsync();
        }

        await db.Notes.Where(n => n.CourseId == courseId).ExecuteDeleteAsync();
        await db.CourseGoals.Where(g => g.CourseId == courseId).ExecuteDeleteAsync();
        var goalPrefix = GoalReminderPrefix(courseId);
        await db.SentReminders.Where(r => r.Key.StartsWith(goalPrefix)).ExecuteDeleteAsync();
        await db.SessionTemplates.Where(t => t.CourseId == courseId).ExecuteDeleteAsync();
        await db.CourseResources.Where(r => r.CourseId == courseId).ExecuteDeleteAsync();
        await db.Assessments.Where(a => a.CourseId == courseId).ExecuteDeleteAsync();
        await db.AssessmentGroups.Where(g => g.CourseId == courseId).ExecuteDeleteAsync();

        var settings = await db.Settings.FirstOrDefaultAsync();
        if (settings != null)
        {
            var selected = CommaSeparatedIds.Parse(settings.SelectedCourseIds);
            var completed = CommaSeparatedIds.Parse(settings.CompletedCourseIds);
            if (selected.Remove(courseId) | completed.Remove(courseId))
            {
                settings.SelectedCourseIds = string.Join(",", selected);
                settings.CompletedCourseIds = string.Join(",", completed);
                settings.Version++;
            }
        }
        return impact;
    }

    // The session reminders are keyed "{sessionId}:reminder{n}" (BackgroundTaskService.Reminders); a
    // key list cannot be built per session in SQL for hundreds of sessions, and the table only holds
    // markers of the recent past, so the matching is done on the (small) set of such keys.
    private static async Task DeleteSessionReminderMarkersAsync(StudyLifeDb db, List<int> sessionIds)
    {
        var ids = sessionIds.ToHashSet();
        var markers = await db.SentReminders.Where(r => r.Key.Contains(":reminder") && !r.Key.StartsWith(CourseReminderKeys.GoalPrefix)).ToListAsync();
        var stale = markers.Where(r =>
        {
            var colon = r.Key.IndexOf(':');
            return colon > 0 && int.TryParse(r.Key.AsSpan(0, colon), out var id) && ids.Contains(id);
        }).ToList();
        if (stale.Count > 0) db.SentReminders.RemoveRange(stale);
        await db.SaveChangesAsync();
    }
}
