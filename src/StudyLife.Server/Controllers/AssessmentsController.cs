// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StudyLife.Server.Auth;
using StudyLife.Server.Services;
using StudyLife.Shared;

namespace StudyLife.Server.Controllers;

/// <summary>
/// The assessments of a course: groups and the assessments a course grade is built from. The read
/// (<c>GET assessments</c>) is open to signed-in sessions and to API clients that were granted the
/// read-only <c>Assessments.GetAll</c> scope (<see cref="ApiKeyScopes"/>); every write stays
/// session-only (add-ons read, only the app edits). 404 for a course the caller does not have, 400 with the coded problem
/// (<c>assessment-invalid</c>, <c>errors[].code/field</c>) for a rejected body. Writes are blocked on
/// a demo instance like every other write.
/// </summary>
[ApiController]
[Route("api/courses/{courseId:int}")]
public class AssessmentsController : ControllerBase
{
    private readonly IAssessmentService _assessments;

    public AssessmentsController(IAssessmentService assessments) => _assessments = assessments;

    /// <summary>
    /// Groups and assessments of the course. Scope <c>Assessments.GetAll</c> (default ApiAccess policy:
    /// a session, or an API client granted the scope).
    /// </summary>
    [HttpGet("assessments")]
    public async Task<ActionResult<CourseAssessmentsDto>> GetAll(int courseId) =>
        (await _assessments.GetAsync(courseId)).ToActionResult(this);

    [HttpPost("assessments")]
    [Authorize(Policy = StudyLifeAuthorizationPolicies.SessionOnly)]
    public async Task<ActionResult<AssessmentDto>> Create(int courseId, AssessmentRequestDto request) =>
        (await _assessments.CreateAsync(courseId, request)).ToActionResult(this);

    /// <summary>Replaces the assessment (an omitted SortOrder keeps the position).</summary>
    [HttpPut("assessments/{id:int}")]
    [Authorize(Policy = StudyLifeAuthorizationPolicies.SessionOnly)]
    public async Task<ActionResult<AssessmentDto>> Update(int courseId, int id, AssessmentRequestDto request) =>
        (await _assessments.UpdateAsync(courseId, id, request)).ToActionResult(this);

    [HttpDelete("assessments/{id:int}")]
    [Authorize(Policy = StudyLifeAuthorizationPolicies.SessionOnly)]
    public async Task<IActionResult> Delete(int courseId, int id) =>
        (await _assessments.DeleteAsync(courseId, id)).ToNoContentResult(this);

    [HttpPost("assessment-groups")]
    [Authorize(Policy = StudyLifeAuthorizationPolicies.SessionOnly)]
    public async Task<ActionResult<AssessmentGroupDto>> CreateGroup(int courseId, AssessmentGroupRequestDto request) =>
        (await _assessments.CreateGroupAsync(courseId, request)).ToActionResult(this);

    /// <summary>Replaces the group (an omitted SortOrder keeps the position).</summary>
    [HttpPut("assessment-groups/{id:int}")]
    [Authorize(Policy = StudyLifeAuthorizationPolicies.SessionOnly)]
    public async Task<ActionResult<AssessmentGroupDto>> UpdateGroup(int courseId, int id, AssessmentGroupRequestDto request) =>
        (await _assessments.UpdateGroupAsync(courseId, id, request)).ToActionResult(this);

    /// <summary>
    /// Deletes the group. Its assessments move to the top level of the course, unless
    /// <c>deleteAssessments=true</c> is given - then they are deleted with it.
    /// </summary>
    [HttpDelete("assessment-groups/{id:int}")]
    [Authorize(Policy = StudyLifeAuthorizationPolicies.SessionOnly)]
    public async Task<IActionResult> DeleteGroup(int courseId, int id, [FromQuery] bool deleteAssessments = false) =>
        (await _assessments.DeleteGroupAsync(courseId, id, deleteAssessments)).ToNoContentResult(this);
}
