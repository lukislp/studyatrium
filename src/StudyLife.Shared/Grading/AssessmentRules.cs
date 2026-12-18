// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

namespace StudyLife.Shared.Grading;

/// <summary>What is wrong with an assessment group or an assessment.</summary>
public enum AssessmentErrorCode
{
    /// <summary>The name is empty or only whitespace.</summary>
    NameEmpty,

    /// <summary>The name is longer than <see cref="AssessmentRules.MaxNameLength"/>.</summary>
    NameTooLong,

    /// <summary>The weight is below 0.</summary>
    WeightNegative,

    /// <summary>The weight is above <see cref="AssessmentRules.MaxWeight"/>.</summary>
    WeightTooLarge,

    /// <summary>The score is not a valid value of the course's effective scale.</summary>
    ScoreOutOfScale,

    /// <summary>The group does not exist in the same course (groups are one level, per course).</summary>
    GroupNotInCourse,

    /// <summary>The course already holds <see cref="AssessmentRules.MaxGroupsPerCourse"/> groups.</summary>
    TooManyGroups,

    /// <summary>The course already holds <see cref="AssessmentRules.MaxAssessmentsPerCourse"/> assessments.</summary>
    TooManyAssessments,
}

/// <summary>One validation error: what (<see cref="Code"/>) and where (<see cref="Field"/>, e.g. "score").</summary>
public readonly record struct AssessmentError(AssessmentErrorCode Code, string Field);

/// <summary>
/// Validation of assessment groups and assessments: pure, no I/O. The caller (the server's
/// assessment service) supplies the facts the rules need but cannot know - the course's
/// effective scale, how many rows the course already has, whether a group belongs to the course.
/// </summary>
public static class AssessmentRules
{
    /// <summary>Longest name of a group or an assessment (after trimming).</summary>
    public const int MaxNameLength = 120;

    /// <summary>Largest weight. Weights are relative, so this only keeps arithmetic far from overflow.</summary>
    public const decimal MaxWeight = 1000m;

    /// <summary>Most groups one course may hold.</summary>
    public const int MaxGroupsPerCourse = 50;

    /// <summary>Most assessments one course may hold (grouped or not).</summary>
    public const int MaxAssessmentsPerCourse = 200;

    /// <summary>The name as stored: trimmed; null counts as empty.</summary>
    public static string NormalizeName(string? name) => (name ?? "").Trim();

    /// <summary>Problems of a group's own fields; empty when valid.</summary>
    public static IReadOnlyList<AssessmentError> ValidateGroup(string? name, decimal weight)
    {
        var errors = new List<AssessmentError>();
        ValidateName(name, errors);
        ValidateWeight(weight, errors);
        return errors;
    }

    /// <summary>
    /// Problems of an assessment's own fields; empty when valid. <paramref name="score"/> null =
    /// not graded yet; otherwise it must be a value of <paramref name="scale"/> (the course's
    /// effective scale, see <see cref="CourseGradingOverride.ApplyTo"/>).
    /// </summary>
    public static IReadOnlyList<AssessmentError> ValidateAssessment(string? name, decimal weight, decimal? score, GradeScale scale)
    {
        ArgumentNullException.ThrowIfNull(scale);
        var errors = new List<AssessmentError>();
        ValidateName(name, errors);
        ValidateWeight(weight, errors);
        if (score is { } value && !scale.IsValidValue(value))
            errors.Add(new AssessmentError(AssessmentErrorCode.ScoreOutOfScale, "score"));
        return errors;
    }

    private static void ValidateName(string? name, List<AssessmentError> errors)
    {
        var normalized = NormalizeName(name);
        if (normalized.Length == 0) errors.Add(new AssessmentError(AssessmentErrorCode.NameEmpty, "name"));
        else if (normalized.Length > MaxNameLength) errors.Add(new AssessmentError(AssessmentErrorCode.NameTooLong, "name"));
    }

    private static void ValidateWeight(decimal weight, List<AssessmentError> errors)
    {
        if (weight < 0m) errors.Add(new AssessmentError(AssessmentErrorCode.WeightNegative, "weight"));
        else if (weight > MaxWeight) errors.Add(new AssessmentError(AssessmentErrorCode.WeightTooLarge, "weight"));
    }
}
