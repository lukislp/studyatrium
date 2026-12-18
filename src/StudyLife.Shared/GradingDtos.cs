// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.ComponentModel.DataAnnotations;
using StudyLife.Shared.Grading;

namespace StudyLife.Shared;

// Assessments of a course: the parts a course grade is built from (an exam, ten quizzes, a lab
// report). Routes: /api/courses/{courseId}/assessments and /api/courses/{courseId}/assessment-groups.
// CourseId is the public course id (CourseDto.Id) like everywhere else. Nothing here changes a
// grade a user sees yet; the calculator (StudyLife.Shared.Grading) reads these rows in a later step.

/// <summary>A group of assessments of one course ("Quizzes", weight 20). One level only.</summary>
public class AssessmentGroupDto
{
    public int Id { get; set; }
    /// <summary>The public course id (CourseDto.Id).</summary>
    public int CourseId { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Relative weight among the course's top-level assessments and groups (0 to <see cref="AssessmentRules.MaxWeight"/>).</summary>
    public decimal Weight { get; set; }
    public int SortOrder { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

/// <summary>Body of POST/PUT /api/courses/{courseId}/assessment-groups[/{id}]; a PUT replaces the whole group.</summary>
public class AssessmentGroupRequestDto
{
    [MaxLength(AssessmentRules.MaxNameLength * 2)]
    public string Name { get; set; } = "";
    public decimal Weight { get; set; } = 1m;
    /// <summary>Position in the list; null on a POST = last, null on a PUT = unchanged.</summary>
    public int? SortOrder { get; set; }
}

/// <summary>One assessment of a course: an exam, a quiz, a lab report.</summary>
public class AssessmentDto
{
    public int Id { get; set; }
    /// <summary>The public course id (CourseDto.Id).</summary>
    public int CourseId { get; set; }
    /// <summary>The group it belongs to; null = a top-level assessment.</summary>
    public int? GroupId { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Relative weight among its siblings (0 to <see cref="AssessmentRules.MaxWeight"/>).</summary>
    public decimal Weight { get; set; }
    /// <summary>The score in the course's effective scale; null = not graded yet.</summary>
    public decimal? Score { get; set; }
    /// <summary>Due or exam date (naive local date, like every date in this API); null = none.</summary>
    public DateTime? DueDate { get; set; }
    public int SortOrder { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

/// <summary>Body of POST/PUT /api/courses/{courseId}/assessments[/{id}]; a PUT replaces the whole assessment.</summary>
public class AssessmentRequestDto
{
    /// <summary>A group of the same course; null = top-level.</summary>
    public int? GroupId { get; set; }
    [MaxLength(AssessmentRules.MaxNameLength * 2)]
    public string Name { get; set; } = "";
    public decimal Weight { get; set; } = 1m;
    /// <summary>The score in the course's effective scale; null = not graded yet.</summary>
    public decimal? Score { get; set; }
    public DateTime? DueDate { get; set; }
    /// <summary>Position in the list; null on a POST = last, null on a PUT = unchanged.</summary>
    public int? SortOrder { get; set; }
}

/// <summary>Response of GET /api/courses/{courseId}/assessments: everything the course is graded from.</summary>
public class CourseAssessmentsDto
{
    public int CourseId { get; set; }
    public List<AssessmentGroupDto> Groups { get; set; } = new();
    public List<AssessmentDto> Assessments { get; set; } = new();
}
