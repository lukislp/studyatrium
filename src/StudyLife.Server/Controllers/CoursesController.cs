// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using StudyLife.Server.Data;
using StudyLife.Server.Services;
using StudyLife.Shared;

namespace StudyLife.Server.Controllers;

[ApiController]
[Route("api/courses")]
public class CoursesController : ControllerBase
{
    private readonly IDistributedCache _cache;
    private readonly StudyLifeDb _db;

    public CoursesController(IDistributedCache cache, StudyLifeDb db)
    {
        _cache = cache;
        _db = db;
    }

    /// <param name="program">
    /// Optional explicit study-program id (0 = no programme: an empty list). Serves the client
    /// mainly as a URL cache-buster: the response carries a browser-side max-age, and without a
    /// program-specific URL, switching study programs would keep seeing the cached course
    /// list of the previous program for up to an hour. Without a parameter (existing clients,
    /// Home Assistant) the active study program is resolved from settings; no active programme
    /// gives an empty list.
    /// </param>
    /// <param name="v">
    /// The programme's structure version (StudyProgramSummaryDto.Version) as the client knows
    /// it. Ignored by the server - it reads the current version itself - and only there to make
    /// the URL, and with it the browser's hour-long cache entry, change when the programme does.
    /// </param>
    [HttpGet]
    public async Task<ActionResult<IEnumerable<CourseDto>>> GetAll([FromQuery] int? program = null, [FromQuery] int? v = null)
    {
        int? programId;
        if (program.HasValue)
        {
            programId = program.Value == 0 ? null : program.Value;
        }
        else
        {
            var settings = await _db.Settings.AsNoTracking().FirstOrDefaultAsync();
            programId = settings?.ActiveStudyProgramId;
        }

        int? version = programId is int requested
            ? await _db.StudyPrograms.AsNoTracking()
                .Where(p => p.Id == requested)
                .Select(p => (int?)p.Version)
                .FirstOrDefaultAsync()
            : null;

        // No programme, or an unknown/foreign id (e.g. stale client state): an empty catalog.
        // Deliberately without a browser max-age - the list fills as soon as the user creates a
        // programme, and that must not wait for an hour-old cache entry.
        if (programId is not int id || version is not int programVersion)
            return Ok(Array.Empty<CourseDto>());

        // A programme can only change by bumping its Version, so the cache key carries it and an
        // edit can never be served from the old entry. The same version in the client's URL (?v=)
        // does that for the browser's hour-long max-age, and the program-specific URL
        // (?program=...) keeps the browser caches of the different programs apart.
        return await _cache.GetOrSetAsync<IEnumerable<CourseDto>>(this, $"courses:program:{id}:v{programVersion}", TimeSpan.FromHours(1),
            async () => await StudyProgramCatalog.LoadCoursesAsync(_db, id),
            clientMaxAge: TimeSpan.FromHours(1));
    }
}
