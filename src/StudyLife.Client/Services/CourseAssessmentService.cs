// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using StudyLife.Shared;
using StudyLife.Shared.Grading;

namespace StudyLife.Client.Services;

/// <summary>How a write to the assessments ended.</summary>
public enum AssessmentWriteOutcome
{
    /// <summary>Saved.</summary>
    Done,
    /// <summary>The server refused the values (400); <see cref="AssessmentWriteResult.Errors"/> says which rule when it named one.</summary>
    Rejected,
    /// <summary>The course or the row is gone (404): changed elsewhere.</summary>
    NotFound,
    /// <summary>Writes are blocked (403): the demo instance.</summary>
    Blocked,
    /// <summary>No answer (offline, server error).</summary>
    Failed,
}

public sealed record AssessmentWriteResult(AssessmentWriteOutcome Outcome, IReadOnlyList<AssessmentError>? Errors = null)
{
    public bool Succeeded => Outcome == AssessmentWriteOutcome.Done;
}

/// <summary>
/// A 400 the server answered an assessment write with: an RFC 9457 problem of type
/// <c>assessment-invalid</c> whose coded <c>errors</c> are the kebab-case <see cref="AssessmentErrorCode"/>
/// and the field (<c>name</c>, <c>weight</c>, <c>score</c>, <c>groupId</c>, <c>courseId</c>), so the client shows
/// its own localised text, the same as for its own check.
/// </summary>
public static class AssessmentProblem
{
    public const string Type = "assessment-invalid";

    /// <summary>The errors of a problem body; null when it is no assessment problem.</summary>
    public static IReadOnlyList<AssessmentError>? TryParse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out var typeElement)
                || typeElement.ValueKind != JsonValueKind.String) return null;
            var type = typeElement.GetString() ?? "";
            var slash = type.LastIndexOf('/');
            if (slash >= 0) type = type[(slash + 1)..];
            if (type != Type) return null;

            var errors = new List<AssessmentError>();
            if (root.TryGetProperty("errors", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in list.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    var code = item.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
                    var field = item.TryGetProperty("field", out var f) && f.ValueKind == JsonValueKind.String ? f.GetString() : null;
                    errors.Add(new AssessmentError(ParseCode(code), field ?? ""));
                }
            }
            return errors;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>"score-out-of-scale" to <see cref="AssessmentErrorCode.ScoreOutOfScale"/>; a code this client does not know reads as a name problem.</summary>
    public static AssessmentErrorCode ParseCode(string? kebab) =>
        Enum.TryParse<AssessmentErrorCode>((kebab ?? "").Replace("-", ""), ignoreCase: true, out var code) && Enum.IsDefined(code)
            ? code
            : AssessmentErrorCode.NameEmpty;
}

/// <summary>
/// The assessment editor's calls: <c>api/courses/{courseId}/assessments</c> and <c>.../assessment-groups</c>.
/// Not a DI registration: the native apps build their own service container (see <see cref="AiConsentState"/>),
/// so the editor creates it from the HttpClient it already has. Every method answers with an outcome instead
/// of throwing; the editor reloads the course after a write, so what it shows is always the server's state.
/// </summary>
public sealed class CourseAssessmentService
{
    private readonly HttpClient _http;

    public CourseAssessmentService(HttpClient http) => _http = http;

    /// <summary>The groups and assessments of the course, or null when they can't be read.</summary>
    public async Task<CourseAssessmentsDto?> LoadAsync(int courseId)
    {
        try
        {
            return await _http.GetFromJsonAsync<CourseAssessmentsDto>(Url(courseId, "assessments"), StudyLifeJson.Options);
        }
        catch
        {
            return null;
        }
    }

    public Task<AssessmentWriteResult> CreateAsync(int courseId, AssessmentRequestDto request) =>
        SendAsync(() => _http.PostAsJsonAsync(Url(courseId, "assessments"), request, StudyLifeJson.Options));

    public Task<AssessmentWriteResult> UpdateAsync(int courseId, int id, AssessmentRequestDto request) =>
        SendAsync(() => _http.PutAsJsonAsync(Url(courseId, $"assessments/{id}"), request, StudyLifeJson.Options));

    public Task<AssessmentWriteResult> DeleteAsync(int courseId, int id) =>
        SendAsync(() => _http.DeleteAsync(Url(courseId, $"assessments/{id}")));

    public Task<AssessmentWriteResult> CreateGroupAsync(int courseId, AssessmentGroupRequestDto request) =>
        SendAsync(() => _http.PostAsJsonAsync(Url(courseId, "assessment-groups"), request, StudyLifeJson.Options));

    public Task<AssessmentWriteResult> UpdateGroupAsync(int courseId, int id, AssessmentGroupRequestDto request) =>
        SendAsync(() => _http.PutAsJsonAsync(Url(courseId, $"assessment-groups/{id}"), request, StudyLifeJson.Options));

    /// <summary>Deletes the group; its assessments move to the top level, or are deleted with it.</summary>
    public Task<AssessmentWriteResult> DeleteGroupAsync(int courseId, int id, bool deleteAssessments) =>
        SendAsync(() => _http.DeleteAsync(Url(courseId, $"assessment-groups/{id}") + (deleteAssessments ? "?deleteAssessments=true" : "")));

    private static string Url(int courseId, string path) => $"api/courses/{courseId}/{path}";

    private static async Task<AssessmentWriteResult> SendAsync(Func<Task<HttpResponseMessage>> send)
    {
        try
        {
            using var response = await send();
            if (response.IsSuccessStatusCode) return new(AssessmentWriteOutcome.Done);
            switch (response.StatusCode)
            {
                case HttpStatusCode.BadRequest:
                    return new(AssessmentWriteOutcome.Rejected, AssessmentProblem.TryParse(await ReadBodyAsync(response)));
                case HttpStatusCode.NotFound:
                    return new(AssessmentWriteOutcome.NotFound);
                case HttpStatusCode.Forbidden:
                    return new(AssessmentWriteOutcome.Blocked);
                default:
                    return new(AssessmentWriteOutcome.Failed);
            }
        }
        catch
        {
            return new(AssessmentWriteOutcome.Failed);
        }
    }

    private static async Task<string?> ReadBodyAsync(HttpResponseMessage response)
    {
        try
        {
            return await response.Content.ReadAsStringAsync();
        }
        catch
        {
            return null;
        }
    }
}
