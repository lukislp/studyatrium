// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Text;
using System.Text.Json;
using StudyLife.Shared;
using StudyLife.Shared.Grading;

namespace StudyLife.Server.Services;

/// <summary>
/// The one place grading values go to and come from the database: the programme's scheme and a
/// course's override are stored as JSON text with the converters of <see cref="StudyLifeJsonContext"/>
/// (so the string ids of the shared types, never member names, are what is persisted), and read back
/// into the pure types of <c>StudyLife.Shared.Grading</c>. Also resolves what applies to a course
/// (<see cref="Effective"/>) and maps rule errors to the stable problem codes of the API.
/// Everything here is deterministic and free of I/O.
/// </summary>
public static class GradingSchemeStore
{
    /// <summary>Problem type of a rejected grading scheme or course override.</summary>
    public const string SchemeProblemType = "grading-scheme-invalid";

    /// <summary>Problem type of a rejected assessment group or assessment.</summary>
    public const string AssessmentProblemType = "assessment-invalid";

    /// <summary>Problem type of a scheme/override change that would leave stored assessment scores or final grades outside the new scale.</summary>
    public const string ScoresOutOfScaleProblemType = "assessment-scores-out-of-scale";

    /// <summary>Error code (in <see cref="ScoresOutOfScaleProblemType"/>) of a course whose stored assessment score would leave the new scale.</summary>
    public const string ScoreOutOfScaleErrorCode = "assessment-score-out-of-scale";

    /// <summary>Error code (in <see cref="ScoresOutOfScaleProblemType"/>) of a course whose stored final grade would leave the new scale.</summary>
    public const string FinalGradeOutOfScaleErrorCode = "final-grade-out-of-scale";

    /// <summary>The scheme as stored text.</summary>
    public static string Serialize(GradingScheme scheme) =>
        JsonSerializer.Serialize(scheme, StudyLifeJsonContext.Default.GradingScheme);

    /// <summary>
    /// The scheme a programme row holds: its stored one, or the Germany preset for NULL/empty text.
    /// Text that no longer reads as a scheme (a hand-edited database) also falls back to Germany
    /// rather than breaking every screen that loads the programme; writes always go through
    /// <see cref="GradingSchemeRules"/> first, so the application itself never stores such text.
    /// </summary>
    public static GradingScheme ReadScheme(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return GradingPresets.Germany;
        try
        {
            var scheme = JsonSerializer.Deserialize(json, StudyLifeJsonContext.Default.GradingScheme);
            return scheme is not null && GradingSchemeRules.IsValid(scheme) ? scheme : GradingPresets.Germany;
        }
        catch (JsonException)
        {
            return GradingPresets.Germany;
        }
    }

    /// <summary>The override as stored text; null for "nothing overridden".</summary>
    public static string? Serialize(CourseScaleOverride? scale, PassRule? passRule)
    {
        var value = new CourseGradingOverride(scale, passRule);
        return value.IsEmpty ? null : JsonSerializer.Serialize(value, StudyLifeJsonContext.Default.CourseGradingOverride);
    }

    /// <summary>The override a course row holds; null (and for unreadable text) = nothing overridden.</summary>
    public static CourseGradingOverride? ReadOverride(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var value = JsonSerializer.Deserialize(json, StudyLifeJsonContext.Default.CourseGradingOverride);
            if (value is null || value.IsEmpty) return null;
            return CourseGradingOverrideRules.Validate(value.Scale, value.PassRule).Count == 0 ? value : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The scheme that applies to a course: the programme's, with the course's override on top.</summary>
    public static GradingScheme Effective(string? programmeJson, string? courseOverrideJson)
    {
        var programme = ReadScheme(programmeJson);
        return ReadOverride(courseOverrideJson)?.ApplyTo(programme) ?? programme;
    }

    // ── Problem mapping ──────────────────────────────────────────────────────────────────────

    /// <summary>A rule error as the API reports it: "PassMarkOutsideScale" -> "pass-mark-outside-scale".</summary>
    public static ValidationError ToValidationError(GradingSchemeError error, string fieldPrefix = "") =>
        new(Kebab(error.Code.ToString()), fieldPrefix + error.Field);

    /// <inheritdoc cref="ToValidationError(GradingSchemeError, string)"/>
    public static ValidationError ToValidationError(AssessmentError error) =>
        new(Kebab(error.Code.ToString()), error.Field);

    /// <summary>The 400 for a rejected scheme or override.</summary>
    public static ValidationProblem SchemeProblem(IEnumerable<ValidationError> errors) =>
        new(SchemeProblemType, errors.ToList());

    /// <summary>The 400 for a rejected group or assessment.</summary>
    public static ValidationProblem AssessmentProblem(IEnumerable<AssessmentError> errors) =>
        new(AssessmentProblemType, errors.Select(ToValidationError).ToList());

    private static string Kebab(string pascal)
    {
        var sb = new StringBuilder(pascal.Length + 4);
        for (var i = 0; i < pascal.Length; i++)
        {
            var c = pascal[i];
            if (char.IsUpper(c))
            {
                if (i > 0) sb.Append('-');
                sb.Append(char.ToLowerInvariant(c));
            }
            else
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }
}
