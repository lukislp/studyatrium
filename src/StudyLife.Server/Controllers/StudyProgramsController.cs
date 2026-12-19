// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StudyLife.Server.Auth;
using StudyLife.Server.Services;
using StudyLife.Shared;
using StudyLife.Shared.Grading;

namespace StudyLife.Server.Controllers;

/// <summary>
/// The user's study programs: list for the switcher in setup, detail (group quotas) for the
/// client's program-aware ECTS calculation, creating a complete study program in one call (by
/// hand, or as a copy of a template), editing and deleting it. Every programme is the user's own
/// row; there is no shared built-in programme. Switching the active study program does NOT go
/// through here, but as a normal settings field (UserSettings.ActiveStudyProgramId,
/// PUT /api/settings) - consistent with all other settings.
/// </summary>
[ApiController]
[Route("api/studyprograms")]
public class StudyProgramsController : ControllerBase
{
    private readonly IStudyProgramService _programs;
    private readonly IStudyProgramCourseService _courses;
    private readonly GradingContextLoader _grading;

    public StudyProgramsController(IStudyProgramService programs, IStudyProgramCourseService courses, GradingContextLoader grading)
    {
        _programs = programs;
        _courses = courses;
        _grading = grading;
    }

    [HttpGet]
    public async Task<ActionResult<List<StudyProgramSummaryDto>>> GetAll() => await _programs.GetSummariesAsync();

    /// <summary>
    /// Sets/removes the purely MANUAL completion flag of a study program. No
    /// automation: the flag is only ever changed through here, never, e.g., at 100% ECTS.
    /// </summary>
    [HttpPut("{id:int}/completed")]
    public async Task<ActionResult<StudyProgramSummaryDto>> SetCompleted(int id, SetStudyProgramCompletedDto request) =>
        (await _programs.SetCompletedAsync(id, request)).ToActionResult(this);

    /// <summary>
    /// Deletes a study program along with its elective groups and courses - see
    /// StudyProgramService.DeleteAsync for what is deliberately NOT deleted along with it and
    /// which programme becomes active instead.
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

    /// <summary>The ready-made programmes "start from template" offers. Session-only.</summary>
    [HttpGet("templates")]
    public ActionResult<List<StudyProgramTemplateDto>> GetTemplates() => _programs.GetTemplates();

    /// <summary>
    /// Creates the caller's own copy of a template (an ordinary programme: editable, archivable,
    /// deletable) and answers with it like POST /api/studyprograms. It does not switch the active
    /// programme. 404 for an unknown template key. Session-only.
    /// </summary>
    [HttpPost("from-template")]
    public async Task<ActionResult<StudyProgramSummaryDto>> CreateFromTemplate(CreateStudyProgramFromTemplateRequestDto request) =>
        (await _programs.CreateFromTemplateAsync(request)).ToActionResult(this);

    /// <summary>
    /// The whole editable structure of a programme (name, groups, courses incl. archived
    /// ones, version). Session-only.
    /// </summary>
    [HttpGet("{id:int}/structure")]
    public async Task<ActionResult<StudyProgramStructureDto>> GetStructure(int id) =>
        (await _programs.GetStructureAsync(id)).ToActionResult(this);

    /// <summary>
    /// Everything the grade calculation knows about the programme as plain data: its grading scheme
    /// and, per course, the own scale/pass-rule override and the assessments (only courses that have
    /// one of them are listed). It is the very <see cref="GradingContext"/> the server calculates
    /// every grade with, so a client that calculates on it (the offline summaries, the assessment
    /// editor's projection) shows the same numbers. A fixed number of queries whatever the course
    /// count. Read-only, scoped to the calling user. A session reaches it, and so does an API client
    /// granted <c>Assessments.GetAll</c> (the scope covers this endpoint, see
    /// <see cref="ApiKeyScopes.Covered"/>): the grading context is what makes the assessments of
    /// a course readable (scale, pass mark, weighting). 404 for a programme the caller does not have.
    /// </summary>
    [HttpGet("{id:int}/grading-context")]
    public async Task<ActionResult<GradingContext>> GetGradingContext(int id)
    {
        var contexts = await _grading.LoadAsync(new[] { id });
        return contexts.TryGetValue(id, out var context) ? context : NotFound();
    }

    /// <summary>
    /// Replaces the structure of a programme (see StudyProgramService.UpdateAsync): 400 for
    /// a broken structure or a missing Version, 404 for an unknown programme,
    /// 409 with the current structure for a stale Version. Session-only.
    /// </summary>
    [HttpPut("{id:int}")]
    public async Task<ActionResult<StudyProgramStructureDto>> Update(int id, UpdateStudyProgramRequestDto request) =>
        (await _programs.UpdateAsync(id, request)).ToActionResult(this);

    /// <summary>
    /// Archives a saved course (StudyProgramCourseService.ArchiveAsync): it keeps its data and its
    /// study time but no longer counts for ECTS/forecast/grade average and is refused for new items.
    /// Answers with the new structure. 404 for an unknown course or a course of another programme.
    /// Session-only; idempotent.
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
