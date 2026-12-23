// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

namespace StudyLife.Shared.Grading;

/// <summary>
/// What the calculation knows about one course beyond today's final grade: its own scale and pass
/// rule (null = the programme's) and its assessments, as the plain inputs of the calculator.
/// </summary>
public sealed record CourseGradingData(
    CourseScaleOverride? ScaleOverride,
    PassRule? PassRuleOverride,
    IReadOnlyList<AssessmentInput> Assessments,
    IReadOnlyList<AssessmentGroupInput> Groups);

/// <summary>
/// The grading facts of ONE programme as plain data: its scheme and the per-course data, keyed by
/// the public course id. A caller that has nothing of this (the offline client today, a programme
/// that never set a scheme) passes null to <see cref="ProgrammeGrades"/>, which means exactly
/// <see cref="Germany"/>: the German preset and no assessments. Loading it is the server's job
/// (<c>GradingContextLoader</c>); this type only carries it into the pure calculation.
/// </summary>
public sealed record GradingContext(GradingScheme Scheme, IReadOnlyDictionary<int, CourseGradingData> Courses)
{
    /// <summary>The Germany preset, no assessments, no overrides: how every number was calculated before schemes existed.</summary>
    public static GradingContext Germany { get; } =
        new(GradingPresets.Germany, new Dictionary<int, CourseGradingData>());

    /// <summary>
    /// The scheme that applies to one course (public id): the programme's scheme with the course's
    /// own scale, pass mark and pass rule where it has them (see <see cref="CourseGradeInput.ResolveScheme"/>).
    /// A course without data of its own grades on the programme's scheme.
    /// </summary>
    public GradingScheme SchemeOfCourse(int courseId) =>
        Courses.TryGetValue(courseId, out var data)
            ? new CourseGradingOverride(data.ScaleOverride, data.PassRuleOverride).ApplyTo(Scheme)
            : Scheme;

    /// <summary>
    /// The same context without semester weights. A figure about ONE semester (the grade history,
    /// the semester comparison) must not be filtered by a programme's year weights: a first year
    /// with weight 0 still has an average of its own.
    /// </summary>
    public GradingContext WithoutPeriodWeights() =>
        Scheme.Aggregation.PeriodWeights is { Count: > 0 }
            ? this with { Scheme = Scheme with { Aggregation = GradeAggregation.CreditWeighted } }
            : this;
}
