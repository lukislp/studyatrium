// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

namespace StudyLife.Shared.Grading;

/// <summary>
/// The grades of one programme as every screen and API reads them: the programme average and, per
/// course, the effective grade with where it comes from. Built by <see cref="Calculate"/>, the one
/// place that maps goals, courses and a <see cref="GradingContext"/> onto the pure calculators.
/// </summary>
/// <param name="Scheme">The scheme the numbers were calculated with.</param>
/// <param name="Result">The programme result (average in the programme's scale, German grade, band, one entry per input).</param>
/// <param name="ByCourse">The result of every course of the input course list, by public course id.</param>
public sealed record ProgrammeGrades(
    GradingScheme Scheme,
    ProgrammeGradeResult Result,
    IReadOnlyDictionary<int, CourseGradeResult> ByCourse)
{
    /// <summary>The average in the programme's own scale (rounded per the scheme), null when no course counts.</summary>
    public decimal? NativeAverage => Result.Grade;

    /// <summary>
    /// The average as a German grade: the field every existing consumer reads. With the German
    /// scale it is the average itself (nothing is converted), otherwise the secondary display of
    /// the scheme.
    /// </summary>
    public decimal? GermanAverage => Scheme.Scale.Kind == GradeScaleKind.GermanGrade ? Result.Grade : Result.GermanGrade;

    /// <summary>
    /// True when <see cref="NativeAverage"/> is only a preview: every graded course is in a period of
    /// weight 0, so nothing counts towards the final result yet and no band is given.
    /// </summary>
    public bool IsAverageProvisional => Result.IsProvisional;

    /// <summary>Number of courses that count in the average.</summary>
    public int CountedCourses => Result.Courses.Count(e => e.Exclusion == AverageExclusion.None);

    /// <summary>
    /// The grade of a course as the grade charts plot it: in the programme's own scale (a course on
    /// another scale is converted like in the average), the final grade or the grade of complete
    /// assessments. Null when the course has no grade, an unfinished one (see
    /// <see cref="IsProvisional"/>: provisional grades are not plotted, the same rule that keeps them
    /// out of the average), an archived course, or one that cannot be put on this scale (pass/fail).
    /// Only the course's period weight does not matter here: a course outside the semester weights
    /// is still plotted.
    /// </summary>
    public decimal? ChartGrade(int courseId) => _chartGrades.TryGetValue(courseId, out var grade) ? grade : null;

    /// <summary>True when the course has a grade derived from unfinished assessments: not counted in the average and not plotted.</summary>
    public bool IsProvisional(int courseId) => _provisional.Contains(courseId);

    private IReadOnlyDictionary<int, decimal> _chartGrades = new Dictionary<int, decimal>();
    private IReadOnlySet<int> _provisional = new HashSet<int>();

    private ProgrammeGrades WithChartIndex()
    {
        var chart = new Dictionary<int, decimal>();
        var provisional = new HashSet<int>();
        foreach (var entry in Result.Courses)
        {
            var id = entry.Course.CourseId;
            if (entry.Exclusion == AverageExclusion.Provisional) provisional.Add(id);
            else if (entry.GradeInProgrammeScale is { } grade && entry.Exclusion != AverageExclusion.Archived) chart.TryAdd(id, grade);
        }
        _chartGrades = chart;
        _provisional = provisional;
        return this;
    }

    /// <summary>
    /// The averages of the courses of this input. Every goal with a grade becomes one input (as
    /// before, also several goals of one course and a goal whose course is not in the list, which
    /// counts with <see cref="CourseGradeInput.OrphanEcts"/> credits); a course without a graded
    /// goal still becomes an input, so a grade derived from its assessments counts too. With a null
    /// <paramref name="context"/> (the Germany preset, no assessments) this is exactly the
    /// ECTS-weighted mean the app has always shown.
    /// </summary>
    public static ProgrammeGrades Calculate(
        IEnumerable<CourseGoalDto> goals, IEnumerable<CourseDto> courses, GradingContext? context = null)
    {
        var ctx = context ?? GradingContext.Germany;
        var courseById = new Dictionary<int, CourseDto>();
        foreach (var course in courses) courseById.TryAdd(course.Id, course);

        var inputs = new List<CourseGradeInput>();
        var withData = new HashSet<int>();
        var graded = new HashSet<int>();
        foreach (var goal in goals)
        {
            if (!goal.Grade.HasValue) continue;
            if (courseById.TryGetValue(goal.CourseId, out var course))
            {
                // Assessments belong to the course once, however many goals it has.
                inputs.Add(ToInput(course, goal.Grade, ctx, attachData: withData.Add(course.Id)));
                graded.Add(course.Id);
            }
            else
            {
                inputs.Add(CourseGradeInput.WithFinalGrade(goal.CourseId, CourseGradeInput.OrphanEcts, 0, goal.Grade));
            }
        }
        foreach (var course in courseById.Values)
        {
            if (graded.Contains(course.Id)) continue;
            inputs.Add(ToInput(course, null, ctx, attachData: true));
        }

        var result = ProgrammeGradeCalculator.Calculate(inputs, ctx.Scheme);
        var byCourse = new Dictionary<int, CourseGradeResult>();
        foreach (var entry in result.Courses)
        {
            if (courseById.ContainsKey(entry.Course.CourseId)) byCourse.TryAdd(entry.Course.CourseId, entry.Course);
        }
        return new ProgrammeGrades(ctx.Scheme, result, byCourse).WithChartIndex();
    }

    private static CourseGradeInput ToInput(CourseDto course, decimal? finalGrade, GradingContext ctx, bool attachData)
    {
        if (attachData && ctx.Courses.TryGetValue(course.Id, out var data))
        {
            return new CourseGradeInput(course.Id, course.Ects, course.Semester, CourseCatalog.IsArchived(course),
                data.ScaleOverride, data.PassRuleOverride, data.Assessments, data.Groups, finalGrade);
        }
        return CourseGradeInput.WithFinalGrade(course.Id, course.Ects, course.Semester, finalGrade, CourseCatalog.IsArchived(course));
    }

    /// <summary>The stable wire id of a grade source: "manual" (a final grade entered on the course), "assessments" (derived) or "none".</summary>
    public static string SourceId(GradeSource source) => source switch
    {
        GradeSource.Override => "manual",
        GradeSource.Derived => "assessments",
        _ => "none",
    };

    /// <summary>The per-course figures that go onto the wire, for the courses that have a grade or a provisional one.</summary>
    public List<CourseGradeDto> ToCourseGradeDtos() =>
        ByCourse.Values
            .Where(c => c.Source != GradeSource.None)
            .OrderBy(c => c.CourseId)
            .Select(ToDto)
            .ToList();

    /// <summary>The wire shape of one course (a course the input did not list reads as "none").</summary>
    public CourseGradeDto GradeOf(int courseId) =>
        ByCourse.TryGetValue(courseId, out var result)
            ? ToDto(result)
            : new CourseGradeDto { CourseId = courseId };

    /// <summary>One course result as its wire shape. Provisional only counts for a grade that exists.</summary>
    public static CourseGradeDto ToDto(CourseGradeResult result) => new()
    {
        CourseId = result.CourseId,
        EffectiveGrade = result.Grade,
        GradeSource = SourceId(result.Source),
        IsProvisional = result.Grade.HasValue && result.IsProvisional,
        GradedShare = result.Source == GradeSource.None ? 0m : result.Coverage,
    };
}
