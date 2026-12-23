// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using Microsoft.EntityFrameworkCore;
using StudyLife.Server.Data;
using StudyLife.Shared.Grading;

namespace StudyLife.Server.Services;

/// <summary>
/// The grade read model: loads what the pure grade calculation needs for a user's programmes (the
/// stored scheme, each course's override, the groups and assessments) and hands it over as
/// <see cref="GradingContext"/>s. Every builder and controller that produces a grade or an average
/// takes its context from here, so the rules for "which scheme, which override, which assessments"
/// live once, and the calculation itself stays in StudyLife.Shared.Grading.
/// <para>
/// Queries are fixed per call, not per course: one for the programmes, one for their courses, one
/// for the groups and one for the assessments of all of them (the global user filter of the
/// context applies to every one).
/// </para>
/// </summary>
public sealed class GradingContextLoader
{
    private readonly StudyLifeDb _db;

    public GradingContextLoader(StudyLifeDb db) => _db = db;

    /// <summary>The context of one programme; Germany without assessments for no programme.</summary>
    public async Task<GradingContext> LoadAsync(int? programId)
    {
        if (programId is not int id) return GradingContext.Germany;
        var all = await LoadAsync(new[] { id });
        return all.GetValueOrDefault(id) ?? GradingContext.Germany;
    }

    /// <summary>
    /// The scheme that applies to one course (public id): its programme's scheme with the course's
    /// own override; an archived course still belongs to its programme and so has its scheme. NULL
    /// when no such course exists (deleted, or an id that never was one): its scale is unknown and
    /// guessing the Germany default would validate a UK course's goal as a German grade. Two small
    /// queries, no assessments: for validating a single value, not for a calculation.
    /// </summary>
    public async Task<GradingScheme?> LoadCourseSchemeAsync(int courseId)
    {
        if (StudyProgramCatalog.ToStoredId(courseId) is not int storedId) return null;
        var course = await _db.CustomCourses.AsNoTracking()
            .Where(c => c.Id == storedId)
            .Select(c => new { c.StudyProgramId, c.GradingOverrideJson })
            .FirstOrDefaultAsync();
        if (course is null) return null;
        var programmeJson = await _db.StudyPrograms.AsNoTracking()
            .Where(p => p.Id == course.StudyProgramId)
            .Select(p => p.GradingSchemeJson)
            .FirstOrDefaultAsync();
        return GradingSchemeStore.Effective(programmeJson, course.GradingOverrideJson);
    }

    /// <summary>The contexts of the given programmes, by programme id (an unknown id has no entry).</summary>
    public async Task<IReadOnlyDictionary<int, GradingContext>> LoadAsync(IReadOnlyCollection<int> programIds)
    {
        var result = new Dictionary<int, GradingContext>();
        if (programIds.Count == 0) return result;

        var programmes = await _db.StudyPrograms.AsNoTracking()
            .Where(p => programIds.Contains(p.Id))
            .Select(p => new { p.Id, p.GradingSchemeJson })
            .ToListAsync();
        if (programmes.Count == 0) return result;

        var courses = await _db.CustomCourses.AsNoTracking()
            .Where(c => programIds.Contains(c.StudyProgramId))
            .Select(c => new { c.Id, c.StudyProgramId, c.GradingOverrideJson })
            .ToListAsync();
        var publicIds = courses.Select(c => StudyProgramCatalog.ToPublicId(c.Id)).ToList();

        var groupEntities = publicIds.Count == 0
            ? new List<AssessmentGroupEntity>()
            : await _db.AssessmentGroups.AsNoTracking().Where(g => publicIds.Contains(g.CourseId)).ToListAsync();
        var assessmentEntities = publicIds.Count == 0
            ? new List<AssessmentEntity>()
            : await _db.Assessments.AsNoTracking().Where(a => publicIds.Contains(a.CourseId)).ToListAsync();
        var groupsByCourse = groupEntities.GroupBy(g => g.CourseId).ToDictionary(g => g.Key, g => g.ToList());
        var assessmentsByCourse = assessmentEntities.GroupBy(a => a.CourseId).ToDictionary(g => g.Key, g => g.ToList());

        foreach (var programme in programmes)
        {
            var data = new Dictionary<int, CourseGradingData>();
            foreach (var course in courses.Where(c => c.StudyProgramId == programme.Id))
            {
                var publicId = StudyProgramCatalog.ToPublicId(course.Id);
                var gradingOverride = GradingSchemeStore.ReadOverride(course.GradingOverrideJson);
                var hasAssessments = assessmentsByCourse.TryGetValue(publicId, out var assessments);
                if (gradingOverride is null && !hasAssessments) continue;
                groupsByCourse.TryGetValue(publicId, out var groups);
                var (top, grouped) = Build(assessments ?? new List<AssessmentEntity>(), groups ?? new List<AssessmentGroupEntity>());
                data[publicId] = new CourseGradingData(gradingOverride?.Scale, gradingOverride?.PassRule, top, grouped);
            }
            result[programme.Id] = new GradingContext(GradingSchemeStore.ReadScheme(programme.GradingSchemeJson), data);
        }
        return result;
    }

    /// <summary>
    /// Maps one course's rows to the calculator's inputs. The rule (which assessment counts where) is
    /// <see cref="AssessmentInputs.Build"/>, shared with the client; this only turns the entities into
    /// the API's rows first.
    /// </summary>
    internal static (IReadOnlyList<AssessmentInput> Top, IReadOnlyList<AssessmentGroupInput> Groups) Build(
        IReadOnlyList<AssessmentEntity> assessments, IReadOnlyList<AssessmentGroupEntity> groups) =>
        AssessmentInputs.Build(
            assessments.Select(AssessmentService.ToDto).ToList(),
            groups.Select(AssessmentService.ToDto).ToList());
}
