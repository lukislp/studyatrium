// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Server.Data;
using StudyLife.Shared;

namespace StudyLife.Server.Services;

/// <summary>A programme as <see cref="StudyProgramWriter.InsertAsync"/> stored it: the row and its
/// groups and courses in the order of the request, each with its id already assigned.</summary>
public sealed record StoredStudyProgram(StudyProgramEntity Program, IReadOnlyList<CourseGroupEntity> Groups,
    IReadOnlyList<CustomCourseEntity> Courses)
{
    /// <summary>The public course ids (CourseDto.Id) in the order of the request's courses.</summary>
    public IReadOnlyList<int> CourseIds => Courses.Select(c => StudyProgramCatalog.ToPublicId(c.Id)).ToList();

    /// <summary>The courses as the API shows them (GET /api/courses), in the order of the request.</summary>
    public List<CourseDto> ToCatalog()
    {
        var groupNames = Groups.ToDictionary(g => g.Id, g => g.Name);
        return Courses.Select(c => StudyProgramCatalog.ToCourseDto(c, groupNames)).ToList();
    }

    /// <summary>ECTS quota per elective group name, as StudyProgramCatalog.LoadGroupQuotasAsync reads it.</summary>
    public Dictionary<string, int> GroupQuotas => Groups.ToDictionary(g => g.Name, g => g.EctsQuota);
}

/// <summary>
/// THE one way a programme row with its groups and courses is written: creating one by hand
/// (StudyProgramService.CreateAsync), starting from a template, the demo and sample data, the
/// one-time upgrade of the former built-in programme (BuiltInProgrammeUpgrade) and the import of
/// an old backup. The caller validates the request (StudyProgramRules.Validate) where it comes
/// from outside, and owns the transaction: the children's ids are only known after each save
/// (codebase style: no navigation properties, only bare int FKs), so a half-written programme must
/// never become visible. The owner is passed explicitly, because the upgrade and the seeders run
/// without a signed-in user.
/// </summary>
public static class StudyProgramWriter
{
    public static async Task<StoredStudyProgram> InsertAsync(StudyLifeDb db, int authUserId,
        CreateStudyProgramRequestDto request, DateTime createdAt)
    {
        var program = new StudyProgramEntity
        {
            AuthUserId = authUserId,
            Name = StudyProgramRules.NormalizeName(request.Name),
            CreatedAt = createdAt,
            // No scheme in the request = none stored (the Germany preset applies); a template or an
            // explicit request stores its own copy. The caller has validated it.
            GradingSchemeJson = request.GradingScheme is { } scheme ? GradingSchemeStore.Serialize(scheme) : null,
        };
        db.StudyPrograms.Add(program);
        await db.SaveChangesAsync();

        var groups = (request.Groups ?? new List<CreateStudyProgramGroupDto>()).Select(g => new CourseGroupEntity
        {
            AuthUserId = authUserId,
            StudyProgramId = program.Id,
            Name = StudyProgramRules.NormalizeName(g.Name),
            EctsQuota = g.EctsQuota,
        }).ToList();
        db.CourseGroups.AddRange(groups);
        await db.SaveChangesAsync();

        var groupIdsByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups) groupIdsByName.TryAdd(group.Name, group.Id);

        var courses = request.Courses.Select(c => new CustomCourseEntity
        {
            AuthUserId = authUserId,
            StudyProgramId = program.Id,
            Semester = c.Semester,
            Name = StudyProgramRules.NormalizeName(c.Name),
            Code = StudyProgramRules.NormalizeCode(c.Code),
            Color = StudyProgramRules.NormalizeColor(c.Color),
            Icon = StudyProgramRules.NormalizeIcon(c.Icon),
            Ects = c.Ects,
            CourseGroupId = string.IsNullOrWhiteSpace(c.Group) ? null : groupIdsByName[c.Group.Trim()],
            Topics = StudyProgramRules.NormalizeTopics(c.Topics),
        }).ToList();
        db.CustomCourses.AddRange(courses);
        await db.SaveChangesAsync();

        return new StoredStudyProgram(program, groups, courses);
    }
}
