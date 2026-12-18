// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

namespace StudyLife.Shared.Grading;

/// <summary>Where a course's grade comes from.</summary>
public enum GradeSource
{
    /// <summary>No grade yet: nothing graded and no final grade entered.</summary>
    None,

    /// <summary>Calculated from the graded assessments.</summary>
    Derived,

    /// <summary>The final grade entered on the course; it wins over the assessments.</summary>
    Override,
}

/// <summary>Whether a course counts as passed.</summary>
public enum PassStatus
{
    /// <summary>Not decided yet: assessments are still open (and no assessment has failed under every_assessment).</summary>
    Undecided,

    /// <summary>Passed.</summary>
    Passed,

    /// <summary>Failed.</summary>
    Failed,
}

/// <summary>
/// The result of one course in its own scale (<see cref="Scale"/>, <see cref="PassMark"/>).
/// </summary>
/// <param name="CourseId">The input's course id.</param>
/// <param name="Grade">The course grade (rounded per the scheme), or null when there is none.</param>
/// <param name="Source">Where the grade comes from.</param>
/// <param name="Coverage">Share of the total assessment weight that is graded, 0..1 (1 for an override).</param>
/// <param name="IsProvisional">True when the grade is derived from incomplete assessments (coverage below 1) or there is none; never for an override.</param>
/// <param name="Pass">The pass decision.</param>
/// <param name="Scale">The scale the grade is in.</param>
/// <param name="PassMark">The pass mark in that scale.</param>
public sealed record CourseGradeResult(
    int CourseId,
    decimal? Grade,
    GradeSource Source,
    decimal Coverage,
    bool IsProvisional,
    PassStatus Pass,
    GradeScale Scale,
    decimal PassMark);

/// <summary>The outcome kind of a projection ("what do I need").</summary>
public enum ProjectionOutcome
{
    /// <summary>The remaining assessments must reach <see cref="GradeProjection.RequiredAverage"/> on average.</summary>
    Required,

    /// <summary>Even the worst possible remaining result reaches the target.</summary>
    AlreadySecured,

    /// <summary>Even the best possible remaining result misses the target.</summary>
    Unreachable,

    /// <summary>Nothing is left to grade (or a final grade is entered), so nothing can change.</summary>
    NoRemaining,
}

/// <summary>
/// A projection result. <see cref="RequiredAverage"/> is set only for
/// <see cref="ProjectionOutcome.Required"/>: the average assessment grade, in the course's scale,
/// needed on the remaining (ungraded) weight.
/// </summary>
public readonly record struct GradeProjection(ProjectionOutcome Outcome, decimal? RequiredAverage);
