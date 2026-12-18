// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Server.Services;
using StudyLife.Shared;

namespace StudyLife.Server.Tests;

/// <summary>
/// The programme the seeded test user (AuthUserId 1, created by a migration) owns in every test
/// database: at host start BuiltInProgrammeUpgrade finds a user who never hid the former built-in
/// programme and gives them their copy of the Applied Artificial Intelligence template. In a fresh
/// database that copy is the first programme (id 1) and its courses are the first course rows, in
/// template order - so the public course id of the template course with former id N is known
/// without asking the server. Tests written against the old built-in ids use <see cref="Id"/>.
/// </summary>
internal static class SeededProgramme
{
    public const int ProgramId = 1;

    /// <summary>The public course id of the copy's course that had the former built-in id <paramref name="legacyId"/>.</summary>
    public static int Id(int legacyId)
    {
        var index = Template.Courses.ToList().FindIndex(c => c.LegacyId == legacyId);
        if (index < 0) throw new ArgumentOutOfRangeException(nameof(legacyId), legacyId, "Not a course of the template.");
        return StudyProgramCatalog.CustomCourseIdOffset + index + 1;
    }

    /// <summary>The copy's courses as GET /api/courses shows them.</summary>
    public static readonly List<CourseDto> Courses = Template.Courses
        .Select((c, i) => new CourseDto
        {
            Id = StudyProgramCatalog.CustomCourseIdOffset + i + 1,
            Semester = c.Semester,
            Name = c.Name,
            Code = c.Code,
            Color = c.Color,
            Icon = c.Icon,
            Ects = c.Ects,
            Group = c.Group,
            Topics = c.Topics.ToList(),
        })
        .ToList();

    public static readonly IReadOnlyDictionary<string, int> Quotas = Template.Groups.ToDictionary(g => g.Name, g => g.EctsQuota);

    private static StudyProgramTemplate Template => StudyProgramTemplates.AppliedAi;
}
