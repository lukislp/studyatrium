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

public sealed record StudyProgramSaveResult(StudyProgramSaveOutcome Outcome, StudyProgramStructureDto? Structure = null);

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
            return new(response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound
                ? StudyProgramSaveOutcome.Rejected
                : StudyProgramSaveOutcome.Failed);
        }
        catch
        {
            return new(StudyProgramSaveOutcome.Failed);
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
