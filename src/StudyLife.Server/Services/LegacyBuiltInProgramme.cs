// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Globalization;
using StudyLife.Server.Data;
using StudyLife.Shared;

namespace StudyLife.Server.Services;

/// <summary>A course id of the former built-in programme that the template does not contain (a
/// course removed from the catalog long ago, or a hand-edited backup), with the name and colour the
/// referencing rows still carry. It becomes an archived course of the copy, so nothing that points
/// at it loses its course.</summary>
public sealed record LegacyOrphanCourse(int LegacyId, string? Name, string? Color);

/// <summary>A user's copy of the former built-in programme and where each old course id went.</summary>
public sealed record LegacyProgrammeCopy(StoredStudyProgram Program, CourseIdMap Map);

/// <summary>
/// The former built-in programme: until this release the degree lived in code
/// (CourseCatalog.AppliedAICourses) and every user shared its course ids 1-62. It now exists only
/// as the template <see cref="StudyProgramTemplates.AppliedAi"/>; the old ids are kept there as
/// <see cref="StudyProgramTemplateCourse.LegacyId"/>. This class is the one place that turns data
/// written against those ids into a user's own copy: the one-time upgrade of existing data
/// (BuiltInProgrammeUpgrade) and the import of a backup written before this release
/// (BackupDataService) both call <see cref="CreateCopyAsync"/>.
/// </summary>
public static class LegacyBuiltInProgramme
{
    /// <summary>A course id from the old shared id space: anything up to
    /// <see cref="StudyProgramCatalog.CustomCourseIdOffset"/>. The built-in catalog used 1-62; the
    /// whole range is treated alike because no other course ever had an id in it.</summary>
    public static bool IsLegacyId(int courseId) => courseId > 0 && courseId <= StudyProgramCatalog.CustomCourseIdOffset;

    /// <summary>What an EMPTY stored SelectedCourseIds meant before this release: the server
    /// answered it with these four built-in courses (SettingsService.ToDto).</summary>
    public static readonly IReadOnlyList<int> DefaultSelectedIds = new[] { 1, 2, 3, 4 };

    /// <summary>
    /// Writes the user's copy of the template (an ordinary programme, see StudyProgramWriter) plus
    /// one archived course per <paramref name="orphans"/> entry the template does not know, and
    /// returns the copy with the map old id -> new public course id covering every template course
    /// and every orphan. The caller owns the transaction and rewrites the references.
    /// </summary>
    public static async Task<LegacyProgrammeCopy> CreateCopyAsync(StudyLifeDb db, int authUserId,
        IEnumerable<LegacyOrphanCourse> orphans, DateTime now)
    {
        var template = StudyProgramTemplates.AppliedAi;
        var templateIds = template.Courses.Where(c => c.LegacyId.HasValue).Select(c => c.LegacyId!.Value).ToHashSet();
        var extra = orphans
            .Where(o => IsLegacyId(o.LegacyId) && !templateIds.Contains(o.LegacyId))
            .GroupBy(o => o.LegacyId)
            .Select(g => g.First())
            .OrderBy(o => o.LegacyId)
            .ToList();

        var request = template.ToCreateRequest();
        foreach (var orphan in extra)
        {
            request.Courses.Add(new CreateStudyProgramCourseDto
            {
                Semester = StudyProgramRules.MinSemester,
                Name = OrphanName(orphan),
                Code = "",
                Color = string.IsNullOrWhiteSpace(orphan.Color) ? StudyProgramRules.DefaultColor : orphan.Color,
                Icon = StudyProgramRules.DefaultIcon,
                Ects = StudyProgramRules.MinEcts,
                Topics = new List<string>(),
            });
        }

        var stored = await StudyProgramWriter.InsertAsync(db, authUserId, request, now);

        var map = new CourseIdMap();
        for (var i = 0; i < template.Courses.Count; i++)
        {
            if (template.Courses[i].LegacyId is int legacyId)
                map.Add(legacyId, StudyProgramCatalog.ToPublicId(stored.Courses[i].Id));
        }
        for (var i = 0; i < extra.Count; i++)
        {
            var course = stored.Courses[template.Courses.Count + i];
            // Archived: it keeps its history but is not offered for anything new and earns no ECTS.
            course.ArchivedAt = now;
            map.Add(extra[i].LegacyId, StudyProgramCatalog.ToPublicId(course.Id));
        }
        if (extra.Count > 0) await db.SaveChangesAsync();

        return new LegacyProgrammeCopy(stored, map);
    }

    private static string OrphanName(LegacyOrphanCourse orphan)
    {
        var name = orphan.Name?.Trim();
        if (string.IsNullOrEmpty(name))
            name = string.Create(CultureInfo.InvariantCulture, $"Course {orphan.LegacyId}");
        return name.Length > StudyProgramRules.MaxNameLength ? name[..StudyProgramRules.MaxNameLength] : name;
    }
}
