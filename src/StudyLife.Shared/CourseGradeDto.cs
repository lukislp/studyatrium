// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

namespace StudyLife.Shared;

/// <summary>
/// The grade of one course as the APIs report it, additive next to the stored final grade.
/// <see cref="EffectiveGrade"/> is in the course's own scale; a manually entered final grade wins
/// over assessments (<see cref="GradeSource"/> "manual"), a grade derived from incomplete
/// assessments is <see cref="IsProvisional"/> and is not counted in the programme average.
/// </summary>
public class CourseGradeDto
{
    /// <summary>The public course id.</summary>
    public int CourseId { get; set; }

    /// <summary>The effective grade, null when there is none.</summary>
    public decimal? EffectiveGrade { get; set; }

    /// <summary>"manual", "assessments" or "none".</summary>
    public string GradeSource { get; set; } = "none";

    /// <summary>True when the grade is derived from incomplete assessments (shown, but not in the average).</summary>
    public bool IsProvisional { get; set; }

    /// <summary>Share of the assessment weight that is graded, 0 to 1 (1 for a manual grade).</summary>
    public decimal GradedShare { get; set; }
}
