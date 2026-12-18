// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

namespace StudyLife.Shared;

public class CourseDto
{
    public int Id { get; set; }
    public int Semester { get; set; } = 1;
    public string Name { get; set; } = "";
    public string Code { get; set; } = "";
    public string Color { get; set; } = "#6C5CE7";
    public string Icon { get; set; } = "📚";
    public List<string> Topics { get; set; } = new();
    /// <summary>ECTS credits of the module.</summary>
    public int Ects { get; set; } = 5;
    /// <summary>Optional subgroup within a semester (e.g. "Elective modules A"). Rendered as a section heading.</summary>
    public string? Group { get; set; }
    /// <summary>When the course was archived, null = active. An archived course keeps its history
    /// (sessions, notes, goal) and still counts for study time and streaks, but no longer for ECTS,
    /// the forecast or the grade average, and it is not offered for new items (see
    /// <see cref="CourseCatalog.IsArchived"/>).</summary>
    public DateTime? ArchivedAt { get; set; }
}

/// <summary>
/// The rules every course list of a study programme is read with: which courses count (not
/// archived) and how many ECTS a programme has and a student has earned, with elective groups
/// capped at their quota. The course lists themselves live in the database (every programme is the
/// user's own; ready-made ones are <see cref="StudyProgramTemplates"/>) and reach every consumer
/// through GET /api/courses - see docs/ARCHITECTURE.md.
/// </summary>
public static class CourseCatalog
{
    /// <summary>True for an archived course (<see cref="CourseDto.ArchivedAt"/> set).</summary>
    public static bool IsArchived(CourseDto course) => course.ArchivedAt != null;

    /// <summary>
    /// The courses that count for ECTS, the forecast and the grade average: every course that is not
    /// archived. THE one definition of that rule - the ECTS calculations below, the forecast, the
    /// grade-average helper and the course lists that offer a course for new work all start from it,
    /// so an archived course (which still counts for study time and streaks, and is therefore still in
    /// the course list the history is read against) cannot slip into one of them.
    /// </summary>
    public static IEnumerable<CourseDto> Creditable(IEnumerable<CourseDto> courses) =>
        courses.Where(c => c.ArchivedAt == null);

    /// <summary>The ids of <paramref name="completedIds"/> that belong to a creditable course of
    /// <paramref name="courses"/> (what "courses completed" counts: an archived course no longer does).</summary>
    public static HashSet<int> CreditableCompletedIds(IEnumerable<CourseDto> courses, IEnumerable<int> completedIds)
    {
        var creditable = Creditable(courses).Select(c => c.Id).ToHashSet();
        return completedIds.Where(creditable.Contains).ToHashSet();
    }

    /// <summary>
    /// Total creditable ECTS of a programme: every ungrouped creditable course in full, every elective
    /// group with its quota from <paramref name="groupEctsQuotas"/>. Groups without a quota entry count
    /// in full.
    /// </summary>
    public static int CalcTotalEcts(IEnumerable<CourseDto> courses, IReadOnlyDictionary<string, int> groupEctsQuotas)
    {
        var courseList = Creditable(courses).ToList();
        var ungrouped = courseList.Where(c => c.Group == null).Sum(c => c.Ects);
        var grouped = courseList
            .Where(c => c.Group != null)
            .GroupBy(c => c.Group!)
            .Sum(g => groupEctsQuotas.TryGetValue(g.Key, out var q) ? q : g.Sum(c => c.Ects));
        return ungrouped + grouped;
    }

    /// <summary>
    /// Creditable ECTS for a set of completed course ids: an elective group credits at most its quota
    /// from <paramref name="groupEctsQuotas"/>, however many of its courses are completed. Groups
    /// without a quota entry count in full; ids that are not a course of <paramref name="courses"/>
    /// are ignored.
    /// </summary>
    public static int CalcEctsEarned(IEnumerable<CourseDto> courses, IEnumerable<int> completedIds, IReadOnlyDictionary<string, int> groupEctsQuotas)
    {
        var completed = new HashSet<int>(completedIds);
        var courseList = Creditable(courses).ToList();

        var ungrouped = courseList
            .Where(c => c.Group == null && completed.Contains(c.Id))
            .Sum(c => c.Ects);

        var grouped = courseList
            .Where(c => c.Group != null && completed.Contains(c.Id))
            .GroupBy(c => c.Group!)
            .Sum(g =>
            {
                var earned = g.Sum(c => c.Ects);
                var quota = groupEctsQuotas.TryGetValue(g.Key, out var q) ? q : earned;
                return Math.Min(earned, quota);
            });

        return ungrouped + grouped;
    }
}
