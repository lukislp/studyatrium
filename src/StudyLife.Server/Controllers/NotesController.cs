// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using Microsoft.AspNetCore.Mvc;
using StudyLife.Server.Services;
using StudyLife.Shared;

namespace StudyLife.Server.Controllers;

[ApiController]
[Route("api/notes")]
public class NotesController : ControllerBase
{
    private readonly INoteService _notes;

    public NotesController(INoteService notes) => _notes = notes;

    /// <summary>
    /// The notes, most recently updated first. Both parameters are opt-in and leave the default
    /// answer unchanged: <paramref name="limit"/> keeps the first N notes and adds the
    /// <c>X-Total-Count</c> header with the number of all notes (<c>limit=0</c> asks for the count
    /// alone); <paramref name="content"/>=false leaves each note's <c>content</c> empty.
    /// </summary>
    [HttpGet]
    public async Task<IEnumerable<NoteDto>> GetAll([FromQuery] int? limit = null, [FromQuery] bool content = true) =>
        (await _notes.ListAsync(limit, content)).ToItems(this, limit);

    /// <summary>
    /// Full-text search over title + content, provider-dependent (SQLite FTS5 vs. Postgres
    /// tsvector, see INoteSearchStrategy) - which implementation is active is decided by
    /// Program.cs analogous to the Database:Provider switch. <paramref name="limit"/> and
    /// <paramref name="content"/> as on <see cref="GetAll"/>; the total counts every hit.
    /// </summary>
    [HttpGet("search")]
    public async Task<IEnumerable<NoteDto>> Search([FromQuery] string? q, [FromQuery] int? limit = null, [FromQuery] bool content = true) =>
        (await _notes.SearchAsync(q, limit, content)).ToItems(this, limit);

    [HttpPost]
    public async Task<ActionResult<NoteDto>> Create(NoteDto dto) =>
        (await _notes.CreateAsync(dto)).ToActionResult(this);

    [HttpPut("{id}")]
    public async Task<IActionResult> Update(int id, NoteDto dto) =>
        (await _notes.UpdateAsync(id, dto)).ToOkResult(this);

    [HttpDelete("{id}")]
    public async Task<IActionResult> Delete(int id) =>
        (await _notes.DeleteAsync(id)).ToNoContentResult(this);
}
