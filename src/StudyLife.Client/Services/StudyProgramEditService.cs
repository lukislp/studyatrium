// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Net;
using System.Net.Http.Json;
using StudyLife.Shared;

namespace StudyLife.Client.Services;

/// <summary>How a save of an edited programme ended.</summary>
public enum StudyProgramSaveOutcome
{
    /// <summary>Saved; <see cref="StudyProgramSaveResult.Structure"/> is the new state (with the new version).</summary>
    Saved,
    /// <summary>The programme was changed elsewhere since the editor loaded it (409);
    /// <see cref="StudyProgramSaveResult.Structure"/> is the current state. Nothing was written.</summary>
    Conflict,
    /// <summary>The server refused the structure (400/404). The editor checks the same rules first, so this is rare.</summary>
    Rejected,
    /// <summary>No answer (offline, server error).</summary>
    Failed,
}

/// <param name="Problem">For <see cref="StudyProgramSaveOutcome.Rejected"/>: the coded grading problem the server named, when it was one.</param>
public sealed record StudyProgramSaveResult(StudyProgramSaveOutcome Outcome, StudyProgramStructureDto? Structure = null, GradingProblem? Problem = null);

/// <summary>How an immediate action on one saved course (archive, restore, delete) ended.</summary>
public enum StudyProgramCourseActionOutcome
{
    /// <summary>Done; <see cref="StudyProgramCourseActionResult.Structure"/> is the programme as it is now.</summary>
    Done,
    /// <summary>The server refused (400/404): e.g. the course is gone, or it is the programme's last one.</summary>
    Rejected,
    /// <summary>No answer (offline, server error).</summary>
    Failed,
}

public sealed record StudyProgramCourseActionResult(StudyProgramCourseActionOutcome Outcome, StudyProgramStructureDto? Structure = null);

/// <summary>
/// The programme editor's two calls (<c>GET api/studyprograms/{id}/structure</c>, <c>PUT
/// api/studyprograms/{id}</c>) and what the rest of the app has to learn from a save. Not a DI
/// registration: the native apps build their own service container (see <see cref="AiConsentState"/>),
/// so the editor's modal creates it from the HttpClient and AppStateService it already has.
/// </summary>
public sealed class StudyProgramEditService
{
    private readonly HttpClient _http;
    private readonly AppStateService _state;

    public StudyProgramEditService(HttpClient http, AppStateService state)
    {
        _http = http;
        _state = state;
    }

    /// <summary>The programme's current structure, or null when it can't be read.</summary>
    public async Task<StudyProgramStructureDto?> LoadAsync(int programId)
    {
        try
        {
            return await _http.GetFromJsonAsync<StudyProgramStructureDto>($"api/studyprograms/{programId}/structure", StudyLifeJson.Options);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Sends the edit. A saved edit tells <see cref="AppStateService"/>, so the course list,
    /// the group quotas and the cached sessions (which carry course names and colours) are read
    /// again and every page shows the new names at once.</summary>
    public async Task<StudyProgramSaveResult> SaveAsync(int programId, UpdateStudyProgramRequestDto request)
    {
        try
        {
            var response = await _http.PutAsJsonAsync($"api/studyprograms/{programId}", request, StudyLifeJson.Options);
            if (response.StatusCode == HttpStatusCode.Conflict)
                return new(StudyProgramSaveOutcome.Conflict, await ReadStructureAsync(response));
            if (response.IsSuccessStatusCode)
            {
                var saved = await ReadStructureAsync(response);
                if (saved == null) return new(StudyProgramSaveOutcome.Failed);
                _state.NoteStudyProgramEdited(saved);
                return new(StudyProgramSaveOutcome.Saved, saved);
            }
            if (response.StatusCode == HttpStatusCode.BadRequest)
                return new(StudyProgramSaveOutcome.Rejected, Problem: GradingProblem.TryParse(await ReadBodyAsync(response)));
            return new(response.StatusCode == HttpStatusCode.NotFound
                ? StudyProgramSaveOutcome.Rejected
                : StudyProgramSaveOutcome.Failed);
        }
        catch
        {
            return new(StudyProgramSaveOutcome.Failed);
        }
    }

    /// <summary>What deleting the course would remove (counts per kind), or null when it can't be read.</summary>
    public async Task<StudyProgramCourseImpactDto?> GetImpactAsync(int programId, int courseId)
    {
        try
        {
            return await _http.GetFromJsonAsync<StudyProgramCourseImpactDto>(CourseUrl(programId, courseId, "impact"), StudyLifeJson.Options);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Archives the course: it keeps its history and study time, but no longer counts for
    /// ECTS, forecast or grade average and takes no new work.</summary>
    public Task<StudyProgramCourseActionResult> ArchiveAsync(int programId, int courseId) =>
        ActAsync(() => _http.PostAsync(CourseUrl(programId, courseId, "archive"), null), reloadSettings: false);

    public Task<StudyProgramCourseActionResult> RestoreAsync(int programId, int courseId) =>
        ActAsync(() => _http.PostAsync(CourseUrl(programId, courseId, "restore"), null), reloadSettings: false);

    /// <summary>Deletes the course with everything that references it. The server also drops it from the
    /// selected/completed course lists, so the settings are read again.</summary>
    public Task<StudyProgramCourseActionResult> DeleteAsync(int programId, int courseId) =>
        ActAsync(() => _http.DeleteAsync(CourseUrl(programId, courseId)), reloadSettings: true);

    private static string CourseUrl(int programId, int courseId, string? action = null) =>
        $"api/studyprograms/{programId}/courses/{courseId}" + (action == null ? "" : "/" + action);

    // The three actions are written at once (no draft, no version precondition); what the rest of the
    // app has to learn is the same as after a save.
    private async Task<StudyProgramCourseActionResult> ActAsync(Func<Task<HttpResponseMessage>> send, bool reloadSettings)
    {
        try
        {
            var response = await send();
            if (response.IsSuccessStatusCode)
            {
                var structure = await ReadStructureAsync(response);
                if (structure == null) return new(StudyProgramCourseActionOutcome.Failed);
                _state.NoteStudyProgramEdited(structure);
                if (reloadSettings) await _state.FetchSettingsFromServerAsync();
                return new(StudyProgramCourseActionOutcome.Done, structure);
            }
            return new(response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound
                ? StudyProgramCourseActionOutcome.Rejected
                : StudyProgramCourseActionOutcome.Failed);
        }
        catch
        {
            return new(StudyProgramCourseActionOutcome.Failed);
        }
    }

    internal static async Task<string?> ReadBodyAsync(HttpResponseMessage response)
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

    private static async Task<StudyProgramStructureDto?> ReadStructureAsync(HttpResponseMessage response)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<StudyProgramStructureDto>(StudyLifeJson.Options);
        }
        catch
        {
            return null;
        }
    }
}
