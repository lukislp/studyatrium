// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using Microsoft.EntityFrameworkCore;
using StudyLife.Server.Data;
using StudyLife.Shared;

namespace StudyLife.Server.Services;

/// <summary>
/// Loads custom study programs (StudyProgramEntity + CourseGroupEntity +
/// CustomCourseEntity) and maps them to the same CourseDto/quota shapes that the
/// built-in CourseCatalog provides - shared between CoursesController (GET /api/courses),
/// StudyProgramsController, and BackgroundTaskService.Reports (achievement check).
/// </summary>
public static class StudyProgramCatalog
{
    /// <summary>
    /// Offset for the externally visible course ids of custom courses
    /// (CourseDto.Id = Offset + CustomCourseEntity.Id). Prevents collisions with the
    /// hardcoded ids of the built-in catalog (1-62) in Selected-/CompletedCourseIds,
    /// Sessions, and CourseGoals - this keeps ECTS progress cleanly separated per
    /// study program (CalcEctsEarned only counts ids that appear in the
    /// passed-in course catalog).
    /// </summary>
    public const int CustomCourseIdOffset = 100000;

    /// <summary>Courses of a custom study program as a CourseDto list (group name resolved, ids shifted),
    /// archived ones included (CourseDto.ArchivedAt set): the history and the study-time statistics
    /// are read against the full list, and everything that must not see an archived course (ECTS,
    /// forecast, grade average, pickers) asks <see cref="CourseCatalog.Creditable"/>.</summary>
    public static async Task<List<CourseDto>> LoadCoursesAsync(StudyLifeDb db, int programId)
    {
        var groupNames = await db.CourseGroups.AsNoTracking()
            .Where(g => g.StudyProgramId == programId)
            .ToDictionaryAsync(g => g.Id, g => g.Name);

        var courses = await db.CustomCourses.AsNoTracking()
            .Where(c => c.StudyProgramId == programId)
            .OrderBy(c => c.Semester).ThenBy(c => c.Id)
            .ToListAsync();

        return courses.Select(c => ToCourseDto(c, groupNames)).ToList();
    }

    /// <summary>The whole editable structure of a programme (groups, every course incl. the archived
    /// ones, the version): what GET .../structure, the 409 of an edit and every course operation
    /// (archive, restore, delete) answer with, so a client always learns the new version with it.</summary>
    internal static async Task<StudyProgramStructureDto> LoadStructureAsync(StudyLifeDb db, StudyProgramEntity program)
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
                var dto = ToCourseDto(c, groupNames);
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

    /// <summary>The course ids (CourseDto.Id, shifted) of every archived custom course of the user,
    /// across all programmes - for the code paths that work from bare ids (reminders on a goal or a
    /// selected course) and must skip a course that is retired.</summary>
    public static async Task<HashSet<int>> LoadArchivedCourseIdsAsync(StudyLifeDb db)
    {
        var rawIds = await db.CustomCourses.AsNoTracking()
            .Where(c => c.ArchivedAt != null)
            .Select(c => c.Id)
            .ToListAsync();
        return rawIds.Select(id => CustomCourseIdOffset + id).ToHashSet();
    }

    /// <summary>One stored course as the CourseDto every client sees (group name resolved, id shifted).</summary>
    internal static CourseDto ToCourseDto(CustomCourseEntity c, IReadOnlyDictionary<int, string> groupNames) => new()
    {
        Id = CustomCourseIdOffset + c.Id,
        Semester = c.Semester,
        Name = c.Name,
        Code = c.Code,
        Color = c.Color,
        Icon = c.Icon,
        Ects = c.Ects,
        Group = c.CourseGroupId.HasValue && groupNames.TryGetValue(c.CourseGroupId.Value, out var name) ? name : null,
        Topics = StudyProgramRules.SplitTopics(c.Topics),
        ArchivedAt = c.ArchivedAt,
    };

    /// <summary>Group name -> ECTS quota of the study program (semantics like CourseCatalog.GroupEctsQuotas).</summary>
    public static async Task<Dictionary<string, int>> LoadGroupQuotasAsync(StudyLifeDb db, int programId)
    {
        var groups = await db.CourseGroups.AsNoTracking()
            .Where(g => g.StudyProgramId == programId)
            .ToListAsync();
        // ToDictionary instead of ToDictionaryAsync after materialization: group names are
        // unique per POST validation, but defensively the first entry wins.
        var result = new Dictionary<string, int>();
        foreach (var g in groups)
            result.TryAdd(g.Name, g.EctsQuota);
        return result;
    }
}
