// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Shared;

namespace StudyLife.Shared.Tests;

/// <summary>
/// The Applied Artificial Intelligence template as a course catalog with the course ids it had as
/// the former built-in programme (1-62), for tests and golden fixtures written against those ids.
/// Production code never uses these ids: a user's copy has its own.
/// </summary>
internal static class TemplateCatalog
{
    public static readonly List<CourseDto> Courses = StudyProgramTemplates.AppliedAi.Courses
        .Select(c => new CourseDto
        {
            Id = c.LegacyId!.Value,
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

    public static readonly IReadOnlyDictionary<string, int> Quotas =
        StudyProgramTemplates.AppliedAi.Groups.ToDictionary(g => g.Name, g => g.EctsQuota);
}
