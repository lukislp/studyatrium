// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using Microsoft.AspNetCore.Mvc;
using StudyLife.Server.Services;
using StudyLife.Shared;

namespace StudyLife.Server.Controllers;

/// <summary>
/// Custom study programs: list for the switcher in setup, detail (group quotas) for the
/// client's program-aware ECTS calculation, and creating a complete study program in one
/// call. The fixed built-in study program has no DB row and only appears as a synthetic
/// list entry (Id == null). Switching the active study program does NOT go through here,
/// but as a normal settings field (UserSettings.ActiveStudyProgramId, PUT /api/settings) -
/// consistent with all other settings.
/// </summary>
[ApiController]
[Route("api/studyprograms")]
public class StudyProgramsController : ControllerBase
{
    private readonly IStudyProgramService _programs;
    private readonly IStudyProgramCourseService _courses;

    public StudyProgramsController(IStudyProgramService programs, IStudyProgramCourseService courses)
    {
        _programs = programs;
        _courses = courses;
    }

    [HttpGet]
    public async Task<ActionResult<List<StudyProgramSummaryDto>>> GetAll() => await _programs.GetSummariesAsync();

    /// <summary>
    /// Sets/removes the purely MANUAL completion flag of a custom study program. No
    /// automation: the flag is only ever changed through here, never, e.g., at 100% ECTS.
    /// The built-in study program has no DB row and therefore cannot be marked (404).
    /// </summary>
    [HttpPut("{id:int}/completed")]
    public async Task<ActionResult<StudyProgramSummaryDto>> SetCompleted(int id, SetStudyProgramCompletedDto request) =>
        (await _programs.SetCompletedAsync(id, request)).ToActionResult(this);

    /// <summary>
    /// Deletes a custom study program along with its elective groups and courses - see
    /// StudyProgramService.DeleteAsync for what is deliberately NOT deleted along with it and
    /// why deleting a user's last remaining program can be refused with 400.
    /// </summary>
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id) =>
        (await _programs.DeleteAsync(id)).ToNoContentResult(this);

    [HttpGet("{id:int}")]
    public async Task<ActionResult<StudyProgramDetailDto>> Get(int id) =>
        (await _programs.GetAsync(id)).ToActionResult(this);

    [HttpPost]
    public async Task<ActionResult<StudyProgramSummaryDto>> Create(CreateStudyProgramRequestDto request) =>
        (await _programs.CreateAsync(request)).ToActionResult(this);

    /// <summary>
    /// The whole editable structure of a custom programme (name, groups, courses incl. archived
    /// ones, version). Session-only; the built-in programme has no row (404).
    /// </summary>
    [HttpGet("{id:int}/structure")]
    public async Task<ActionResult<StudyProgramStructureDto>> GetStructure(int id) =>
        (await _programs.GetStructureAsync(id)).ToActionResult(this);

    /// <summary>
    /// Replaces the structure of a custom programme (see StudyProgramService.UpdateAsync): 400 for
    /// a broken structure or a missing Version, 404 for an unknown (or the built-in) programme,
    /// 409 with the current structure for a stale Version. Session-only.
    /// </summary>
    [HttpPut("{id:int}")]
    public async Task<ActionResult<StudyProgramStructureDto>> Update(int id, UpdateStudyProgramRequestDto request) =>
        (await _programs.UpdateAsync(id, request)).ToActionResult(this);

    /// <summary>
    /// Archives a saved course (StudyProgramCourseService.ArchiveAsync): it keeps its data and its
    /// study time but no longer counts for ECTS/forecast/grade average and is refused for new items.
    /// Answers with the new structure. 404 for an unknown course, a course of another programme
    /// and the built-in programme. Session-only; idempotent.
    /// </summary>
    [HttpPost("{id:int}/courses/{courseId:int}/archive")]
    public async Task<ActionResult<StudyProgramStructureDto>> ArchiveCourse(int id, int courseId) =>
        (await _courses.ArchiveAsync(id, courseId)).ToActionResult(this);

    /// <summary>Brings an archived course back (idempotent). Answers with the new structure.</summary>
    [HttpPost("{id:int}/courses/{courseId:int}/restore")]
    public async Task<ActionResult<StudyProgramStructureDto>> RestoreCourse(int id, int courseId) =>
        (await _courses.RestoreAsync(id, courseId)).ToActionResult(this);

    /// <summary>What deleting the course would take with it: counts of the rows that reference it.</summary>
    [HttpGet("{id:int}/courses/{courseId:int}/impact")]
    public async Task<ActionResult<StudyProgramCourseImpactDto>> GetCourseImpact(int id, int courseId) =>
        (await _courses.GetImpactAsync(id, courseId)).ToActionResult(this);

    /// <summary>
    /// Deletes the course WITH everything that references it (sessions, notes, goal/grade,
    /// templates, resources) in one transaction - the destructive alternative to archiving; the
    /// client asks the user to confirm it after the impact preview. 400 for the programme's last
    /// course. Answers with the new structure. Session-only.
    /// </summary>
    [HttpDelete("{id:int}/courses/{courseId:int}")]
    public async Task<ActionResult<StudyProgramStructureDto>> DeleteCourse(int id, int courseId) =>
        (await _courses.DeleteAsync(id, courseId)).ToActionResult(this);
}
