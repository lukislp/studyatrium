// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Text.Json;
using StudyLife.Shared.Grading;

namespace StudyLife.Client.Services;

/// <summary>
/// A 400 the server answered a programme save with because of grading: an RFC 9457 problem whose
/// <c>type</c> is <c>grading-scheme-invalid</c> (coded <c>errors</c>: kebab-case rule code and the
/// field path, e.g. <c>pass-mark-outside-scale</c> at <c>gradingScheme.passMark</c>) or
/// <c>assessment-scores-out-of-scale</c> (stored assessment scores and/or final grades would leave the new
/// scale; the raw error codes tell which, see <see cref="Codes"/>). The codes are the
/// ones of <see cref="GradingSchemeErrorCode"/>, so the client shows its own localised text for them,
/// the same as for its own check.
/// </summary>
public sealed record GradingProblem(string Type, IReadOnlyList<GradingSchemeError> Errors, IReadOnlyList<string>? Codes = null)
{
    public const string SchemeInvalidType = "grading-scheme-invalid";
    public const string ScoresOutOfScaleType = "assessment-scores-out-of-scale";

    /// <summary>The error code of a course whose stored final grade would leave the new scale (the server's <c>final-grade-out-of-scale</c>).</summary>
    public const string FinalGradeOutOfScaleCode = "final-grade-out-of-scale";

    public bool IsScoresOutOfScale => Type == ScoresOutOfScaleType;

    /// <summary>The refusal names at least one stored final grade that would leave the new scale.</summary>
    public bool FinalGradesOutOfScale => IsScoresOutOfScale && Codes?.Contains(FinalGradeOutOfScaleCode) == true;

    /// <summary>The refusal is about assessment scores: it names one (or, from a server that does not say which, nothing at all).</summary>
    public bool AssessmentScoresOutOfScale => IsScoresOutOfScale && (Codes is not { Count: > 0 } || Codes.Any(c => c != FinalGradeOutOfScaleCode));

    /// <summary>Reads a problem body; null when it is no grading problem (other 400s keep their generic message).</summary>
    public static GradingProblem? TryParse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out var typeElement)
                || typeElement.ValueKind != JsonValueKind.String) return null;
            var type = typeElement.GetString() ?? "";
            // The type may be a bare code or end in one (a URI).
            var slash = type.LastIndexOf('/');
            if (slash >= 0) type = type[(slash + 1)..];
            if (type != SchemeInvalidType && type != ScoresOutOfScaleType) return null;

            var errors = new List<GradingSchemeError>();
            var codes = new List<string>();
            if (root.TryGetProperty("errors", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in list.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    var code = item.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
                    var field = item.TryGetProperty("field", out var f) && f.ValueKind == JsonValueKind.String ? f.GetString() : null;
                    errors.Add(new GradingSchemeError(ParseCode(code), field ?? ""));
                    codes.Add(code ?? "");
                }
            }
            return new GradingProblem(type, errors, codes);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>"pass-mark-outside-scale" to <see cref="GradingSchemeErrorCode.PassMarkOutsideScale"/>; a code this client
    /// does not know reads as a missing value (shown as "not valid").</summary>
    public static GradingSchemeErrorCode ParseCode(string? kebab) =>
        Enum.TryParse<GradingSchemeErrorCode>((kebab ?? "").Replace("-", ""), ignoreCase: true, out var code)
        && Enum.IsDefined(code)
            ? code
            : GradingSchemeErrorCode.MissingValue;
}
