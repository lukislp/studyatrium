// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Globalization;
using StudyLife.Shared;
using StudyLife.Shared.Grading;

namespace StudyLife.Client.Models;

/// <summary>
/// The working copy of one assessment while it is added or edited: what the form shows (text in the
/// number fields, a "graded" switch, a pass/fail toggle) and how it becomes the request. The rules a
/// value must keep are <see cref="AssessmentRules"/> (the server's own); this class only turns typed
/// text into numbers first, and a text that is no number counts as the matching rule error.
/// </summary>
public sealed class AssessmentDraft
{
    /// <summary>The saved assessment this edits; null = a new one.</summary>
    public int? Id { get; init; }

    /// <summary>The group it belongs to; null = top level.</summary>
    public int? GroupId { get; set; }

    public string Name { get; set; } = "";

    /// <summary>The weight as typed.</summary>
    public string WeightText { get; set; } = "1";

    /// <summary>True once a result exists; false = outstanding (no score).</summary>
    public bool Graded { get; set; }

    /// <summary>The score as typed (every scale but pass/fail).</summary>
    public string ScoreText { get; set; } = "";

    /// <summary>The result on a pass/fail scale: true = passed.</summary>
    public bool Passed { get; set; } = true;

    /// <summary>The due date as the date field holds it ("yyyy-MM-dd"), "" = none.</summary>
    public string DueDate { get; set; } = "";

    public static AssessmentDraft New(int? groupId = null) => new() { GroupId = groupId };

    public static AssessmentDraft From(AssessmentDto assessment, GradeScale scale) => new()
    {
        Id = assessment.Id,
        GroupId = assessment.GroupId,
        Name = assessment.Name,
        WeightText = AssessmentFormat.Weight(assessment.Weight),
        Graded = assessment.Score.HasValue,
        ScoreText = scale.Kind == GradeScaleKind.PassFail ? "" : AssessmentFormat.ScoreInput(assessment.Score, scale),
        Passed = assessment.Score is not { } score || score > 0m,
        DueDate = assessment.DueDate is { } due ? due.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "",
    };

    /// <summary>The weight, or null when the text is no number.</summary>
    public decimal? ParsedWeight => AssessmentFormat.TryParse(WeightText, out var weight) ? weight : null;

    /// <summary>The score of the scale, or null for an outstanding assessment. A graded one whose text is no number has none either (<see cref="Validate"/> says so).</summary>
    public decimal? ParsedScore(GradeScale scale)
    {
        if (!Graded) return null;
        if (scale.Kind == GradeScaleKind.PassFail) return Passed ? 1m : 0m;
        return AssessmentFormat.TryParse(ScoreText, out var score) ? score : null;
    }

    /// <summary>The due date, or null when none (or not a date).</summary>
    public DateTime? ParsedDueDate =>
        DateTime.TryParseExact(DueDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    /// <summary>What <see cref="AssessmentRules"/> finds wrong with the assessment as it would be sent (fields <c>name</c>, <c>weight</c>, <c>score</c>).</summary>
    public IReadOnlyList<AssessmentError> Validate(GradeScale scale)
    {
        var errors = new List<AssessmentError>();
        var weight = ParsedWeight;
        var score = ParsedScore(scale);
        // A weight that is no number is outside 0..1000 like any other; it must not reach the rules as 0.
        errors.AddRange(AssessmentRules.ValidateAssessment(Name, weight ?? -1m, score, scale));
        if (Graded && score is null) errors.Add(new AssessmentError(AssessmentErrorCode.ScoreOutOfScale, "score"));
        return errors;
    }

    /// <summary>The request for a valid draft. <paramref name="sortOrder"/> null = last (new) or unchanged (an edit).</summary>
    public AssessmentRequestDto ToRequest(GradeScale scale, int? sortOrder = null) => new()
    {
        GroupId = GroupId,
        Name = AssessmentRules.NormalizeName(Name),
        Weight = ParsedWeight ?? 0m,
        Score = ParsedScore(scale),
        DueDate = ParsedDueDate,
        SortOrder = sortOrder,
    };
}

/// <summary>The working copy of one assessment group.</summary>
public sealed class AssessmentGroupDraft
{
    public int? Id { get; init; }

    public string Name { get; set; } = "";

    public string WeightText { get; set; } = "1";

    public static AssessmentGroupDraft New() => new();

    public static AssessmentGroupDraft From(AssessmentGroupDto group) => new()
    {
        Id = group.Id,
        Name = group.Name,
        WeightText = AssessmentFormat.Weight(group.Weight),
    };

    public decimal? ParsedWeight => AssessmentFormat.TryParse(WeightText, out var weight) ? weight : null;

    /// <summary>What <see cref="AssessmentRules.ValidateGroup"/> finds wrong (fields <c>name</c>, <c>weight</c>).</summary>
    public IReadOnlyList<AssessmentError> Validate() => AssessmentRules.ValidateGroup(Name, ParsedWeight ?? -1m);

    public AssessmentGroupRequestDto ToRequest(int? sortOrder = null) => new()
    {
        Name = AssessmentRules.NormalizeName(Name),
        Weight = ParsedWeight ?? 0m,
        SortOrder = sortOrder,
    };
}

/// <summary>The requests that only change the position of a saved row (a PUT replaces the whole row, so it carries everything else unchanged).</summary>
public static class AssessmentRequests
{
    public static AssessmentRequestDto Moved(AssessmentDto assessment, int sortOrder) => new()
    {
        GroupId = assessment.GroupId,
        Name = assessment.Name,
        Weight = assessment.Weight,
        Score = assessment.Score,
        DueDate = assessment.DueDate,
        SortOrder = sortOrder,
    };

    public static AssessmentGroupRequestDto Moved(AssessmentGroupDto group, int sortOrder) => new()
    {
        Name = group.Name,
        Weight = group.Weight,
        SortOrder = sortOrder,
    };
}
