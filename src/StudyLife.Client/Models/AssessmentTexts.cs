// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Client.I18nText;
using StudyLife.Shared.Grading;

namespace StudyLife.Client.Models;

/// <summary>
/// The words of the assessment editor that depend on a value, in one place so the editor and the tests
/// agree: the message for a broken rule, what a row says about itself, and the two results the user
/// waits for (the course grade and the projection). The rules and the numbers are Shared's
/// (<see cref="AssessmentRules"/>, <see cref="CourseGradeCalculator"/>); this only picks a text.
/// </summary>
public static class AssessmentTexts
{
    private const string Separator = ", ";

    /// <summary>The message for a broken rule, or null for a code that has no field of its own.</summary>
    public static string? ErrorText(AssessmentText t, AssessmentErrorCode code, GradeScale scale) => code switch
    {
        AssessmentErrorCode.NameEmpty or AssessmentErrorCode.NameTooLong => t.AssessmentErrorName,
        AssessmentErrorCode.WeightNegative or AssessmentErrorCode.WeightTooLarge => t.AssessmentErrorWeight,
        AssessmentErrorCode.ScoreOutOfScale => string.Format(t.AssessmentErrorScore ?? "{0}{1}",
            AssessmentFormat.Score(scale.Min, scale), AssessmentFormat.Score(scale.Max, scale)),
        AssessmentErrorCode.GroupNotInCourse => t.AssessmentErrorGroup,
        AssessmentErrorCode.TooManyGroups or AssessmentErrorCode.TooManyAssessments => t.AssessmentLimitError,
        _ => t.AssessmentSaveError,
    };

    /// <summary>The messages of the errors on one field, joined for its message line; null when there are none.</summary>
    public static string? MessageFor(AssessmentText t, IEnumerable<AssessmentError>? errors, GradeScale scale, string field)
    {
        if (errors == null) return null;
        var messages = errors.Where(e => e.Field == field)
            .Select(e => ErrorText(t, e.Code, scale)).Where(m => !string.IsNullOrEmpty(m)).Distinct().ToList();
        return messages.Count == 0 ? null : string.Join(" ", messages);
    }

    /// <summary>The errors no field of the form shows (a limit, a server refusal), as one message; null when there are none.</summary>
    public static string? UnplacedMessage(AssessmentText t, IEnumerable<AssessmentError>? errors, GradeScale scale, params string[] placedFields)
    {
        if (errors == null) return null;
        var messages = errors.Where(e => !placedFields.Contains(e.Field))
            .Select(e => ErrorText(t, e.Code, scale)).Where(m => !string.IsNullOrEmpty(m)).Distinct().ToList();
        return messages.Count == 0 ? null : string.Join(" ", messages);
    }

    /// <summary>"Exam, weight 60, 1.7" - what a screen reader says for an assessment (and the label of its buttons).</summary>
    public static string RowSummary(AssessmentText t, StudyLife.Shared.AssessmentDto assessment, GradeScale scale)
    {
        var parts = new List<string>
        {
            assessment.Name,
            string.Format(t.AssessmentWeightValue ?? "{0}", AssessmentFormat.Weight(assessment.Weight)),
            ScoreText(t, assessment.Score, scale),
        };
        if (assessment.DueDate is { } due)
            parts.Add(string.Format(t.AssessmentDueValue ?? "{0}", StudyLife.Client.Services.LocalDate.Short(due)));
        return string.Join(Separator, parts);
    }

    /// <summary>"Quizzes, weight 20" - the same for a group.</summary>
    public static string GroupSummary(AssessmentText t, StudyLife.Shared.AssessmentGroupDto group) =>
        string.Join(Separator, group.Name, string.Format(t.AssessmentWeightValue ?? "{0}", AssessmentFormat.Weight(group.Weight)));

    /// <summary>The result of one assessment: the score in its scale, passed/failed on a pass/fail scale, "outstanding" without one.</summary>
    public static string ScoreText(AssessmentText t, decimal? score, GradeScale scale)
    {
        if (score is not { } value) return t.AssessmentOutstanding ?? "";
        if (scale.Kind == GradeScaleKind.PassFail) return (value > 0m ? t.AssessmentPassedValue : t.AssessmentFailedValue) ?? "";
        return AssessmentFormat.Score(value, scale);
    }
}

/// <summary>
/// What the editor says about the course grade: the number (null on a pass/fail scale, which has none to
/// show), where it comes from, how much of it is graded, whether it passes and the band it reaches, and
/// the one sentence a screen reader gets when it changes. Built from the board's result and the texts.
/// </summary>
public sealed record AssessmentResultView(
    string? GradeText, string StateText, string? ShareText, string? PassText, string? BandName, bool FinalGradeWins, string Announcement)
{
    public static AssessmentResultView Build(CourseAssessmentBoard board, AssessmentText t, GradingText g)
    {
        var result = board.Result;
        var scheme = board.Scheme;

        var gradeText = result.Grade is { } grade && scheme.Scale.Kind != GradeScaleKind.PassFail
            ? AssessmentFormat.Grade(grade, scheme)
            : null;

        var state = result.Source switch
        {
            GradeSource.Override => t.AssessmentResultManual,
            GradeSource.Derived => result.IsProvisional ? t.AssessmentResultProvisional : t.AssessmentResultFinal,
            _ => t.AssessmentResultNone,
        } ?? "";

        var share = result.Source != GradeSource.Override && board.HasAssessments
            ? string.Format(t.AssessmentResultShare ?? "{0}", AssessmentFormat.Percent(result.Coverage))
            : null;

        var pass = result.Pass switch
        {
            PassStatus.Passed => t.AssessmentResultPassed,
            PassStatus.Failed => t.AssessmentResultFailed,
            _ => result.Source == GradeSource.None ? null : t.AssessmentResultUndecided,
        };

        var band = board.Band is { } reached
            ? string.Format(t.AssessmentResultBand ?? "{0}", reached.DisplayName(key => GradingTexts.BandKeyName(g, key)))
            : null;

        var parts = new List<string>();
        if (gradeText != null) parts.Add(string.Format(t.AssessmentResultGradeLine ?? "{0}", gradeText));
        if (result.Source != GradeSource.None || gradeText == null) parts.Add(state);
        if (share != null) parts.Add(share);
        if (pass != null) parts.Add(pass);
        if (band != null) parts.Add(band);

        return new AssessmentResultView(gradeText, state, share, pass, band, result.Source == GradeSource.Override,
            string.Join(". ", parts.Where(p => !string.IsNullOrEmpty(p))));
    }
}

/// <summary>Which of the answers of "what do I still need" is shown.</summary>
public enum ProjectionState
{
    /// <summary>No target typed yet, nothing to say.</summary>
    Idle,
    /// <summary>The target is no value of the course's scale.</summary>
    Invalid,
    /// <summary>The outstanding assessments must average <see cref="AssessmentProjectionView.Message"/>.</summary>
    Required,
    /// <summary>The target is reached whatever the outstanding assessments bring.</summary>
    AlreadySecured,
    /// <summary>Even the best outstanding results miss the target.</summary>
    Unreachable,
    /// <summary>Every assessment is graded.</summary>
    NothingOutstanding,
    /// <summary>The course has no assessments to project from.</summary>
    NoAssessments,
    /// <summary>A pass/fail scale has no target to aim for.</summary>
    PassFail,
    /// <summary>A final grade is entered and wins; there is nothing to project until it is removed.</summary>
    FinalGradeWins,
}

/// <summary>The answer to "what do I still need?" for a typed target: which case, and its sentence.</summary>
public sealed record AssessmentProjectionView(ProjectionState State, string Message)
{
    /// <summary>True when the message names a mistake of the input (read as an alert), not an answer.</summary>
    public bool IsError => State == ProjectionState.Invalid;

    public static AssessmentProjectionView Build(CourseAssessmentBoard board, string? targetText, AssessmentText t)
    {
        var scale = board.Scale;
        if (scale.Kind == GradeScaleKind.PassFail) return new(ProjectionState.PassFail, t.AssessmentProjectionPassFail ?? "");
        if (board.HasFinalGrade) return new(ProjectionState.FinalGradeWins, t.AssessmentProjectionManual ?? "");
        if (!board.HasAssessments) return new(ProjectionState.NoAssessments, t.AssessmentProjectionNoAssessments ?? "");

        if (string.IsNullOrWhiteSpace(targetText))
        {
            // Without a target the only answer that does not need one: everything is graded already.
            return board.Project(scale.Best).Outcome == ProjectionOutcome.NoRemaining
                ? new(ProjectionState.NothingOutstanding, t.AssessmentProjectionNothing ?? "")
                : new(ProjectionState.Idle, "");
        }

        if (!AssessmentFormat.TryParse(targetText, out var target) || !board.IsValidTarget(target))
        {
            return new(ProjectionState.Invalid, string.Format(t.AssessmentProjectionError ?? "{0}{1}",
                AssessmentFormat.Score(scale.Min, scale), AssessmentFormat.Score(scale.Max, scale)));
        }

        var projection = board.Project(target);
        return projection.Outcome switch
        {
            ProjectionOutcome.Required => new(ProjectionState.Required,
                string.Format(t.AssessmentProjectionRequired ?? "{0}", AssessmentFormat.Required(projection.RequiredAverage ?? target, scale))),
            ProjectionOutcome.AlreadySecured => new(ProjectionState.AlreadySecured, t.AssessmentProjectionSecured ?? ""),
            ProjectionOutcome.Unreachable => new(ProjectionState.Unreachable, t.AssessmentProjectionUnreachable ?? ""),
            _ => new(ProjectionState.NothingOutstanding, t.AssessmentProjectionNothing ?? ""),
        };
    }
}
