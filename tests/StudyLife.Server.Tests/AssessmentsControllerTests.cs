// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StudyLife.Server.Data;
using StudyLife.Server.Services;
using StudyLife.Shared;
using StudyLife.Shared.Grading;

namespace StudyLife.Server.Tests;

/// <summary>
/// /api/courses/{courseId}/assessments and /assessment-groups: CRUD, the coded validation problem,
/// isolation between users, the archived-course rules and the way a course's assessments follow the
/// course (delete count, hard delete). Every test builds its own programme, so the class shares one factory.
/// </summary>
public class AssessmentsControllerTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory;
    private readonly HttpClient _client;

    public AssessmentsControllerTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    /// <summary>A programme with two courses (the Germany preset applies: grades 1.0-5.0).</summary>
    private async Task<(int ProgramId, int CourseA, int CourseB)> CreateProgrammeAsync(HttpClient? client = null)
    {
        client ??= _client;
        var response = await client.PostAsJsonAsync("/api/studyprograms", new CreateStudyProgramRequestDto
        {
            Name = $"Assess {Guid.NewGuid():N}",
            Courses = new() { new() { Semester = 1, Name = "A", Ects = 5 }, new() { Semester = 1, Name = "B", Ects = 5 } },
        });
        response.EnsureSuccessStatusCode();
        var summary = (await response.Content.ReadFromJsonAsync<StudyProgramSummaryDto>())!;
        var structure = (await client.GetFromJsonAsync<StudyProgramStructureDto>($"/api/studyprograms/{summary.Id}/structure"))!;
        return (summary.Id, structure.Courses[0].Id, structure.Courses[1].Id);
    }

    private static string Url(int courseId, string tail = "assessments") => $"/api/courses/{courseId}/{tail}";

    private async Task<AssessmentGroupDto> CreateGroupAsync(int courseId, string name = "Quizzes", decimal weight = 20m, HttpClient? client = null)
    {
        var response = await (client ?? _client).PostAsJsonAsync(Url(courseId, "assessment-groups"), new AssessmentGroupRequestDto { Name = name, Weight = weight });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AssessmentGroupDto>())!;
    }

    private async Task<AssessmentDto> CreateAssessmentAsync(int courseId, string name = "Exam", decimal weight = 60m, decimal? score = null,
        int? groupId = null, HttpClient? client = null)
    {
        var response = await (client ?? _client).PostAsJsonAsync(Url(courseId),
            new AssessmentRequestDto { Name = name, Weight = weight, Score = score, GroupId = groupId });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AssessmentDto>())!;
    }

    private static async Task<JsonElement> ReadProblemAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonDocument>())!.RootElement.Clone();
    }

    private static List<(string Code, string Field)> Errors(JsonElement problem) =>
        problem.GetProperty("errors").EnumerateArray()
            .Select(e => (e.GetProperty("code").GetString()!, e.GetProperty("field").GetString()!)).ToList();

    private async Task<HttpClient> ClientForNewUserAsync(string displayName)
    {
        var token = await _factory.WithDbAsync(async db =>
        {
            var user = new AuthUserEntity { DisplayName = displayName, CreatedAt = DateTime.UtcNow };
            db.AuthUsers.Add(user);
            await db.SaveChangesAsync();
            var issued = AuthSessionService.IssueSession(db, user.Id, DateTime.UtcNow);
            await db.SaveChangesAsync();
            return issued;
        });
        var client = ApiKeyTestHelpers.CreateClientWithKey(_factory, null);
        client.DefaultRequestHeaders.Add(AuthSessionService.TokenHeaderName, token);
        return client;
    }

    // ── CRUD ─────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task NewCourse_hasNoAssessments()
    {
        var (_, course, _) = await CreateProgrammeAsync();

        var all = await _client.GetFromJsonAsync<CourseAssessmentsDto>(Url(course));

        Assert.Equal(course, all!.CourseId);
        Assert.Empty(all.Groups);
        Assert.Empty(all.Assessments);
    }

    [Fact]
    public async Task CreateGroupsAndAssessments_AreListedInOrder_WithTimestamps()
    {
        var (_, course, _) = await CreateProgrammeAsync();
        var quizzes = await CreateGroupAsync(course, "Quizzes", 20m);
        var labs = await CreateGroupAsync(course, "Labs", 10m);
        var exam = await CreateAssessmentAsync(course, "Exam", 60m, score: 2.0m);
        var quiz1 = await CreateAssessmentAsync(course, "Quiz 1", 1m, groupId: quizzes.Id);

        Assert.Equal(0, quizzes.SortOrder);
        Assert.Equal(1, labs.SortOrder);
        Assert.Equal(0, exam.SortOrder);
        Assert.Equal(1, quiz1.SortOrder);
        Assert.True(exam.CreatedAt > DateTime.UtcNow.AddMinutes(-5));
        Assert.Equal(exam.CreatedAt, exam.UpdatedAt);

        var all = (await _client.GetFromJsonAsync<CourseAssessmentsDto>(Url(course)))!;
        Assert.Equal(new[] { "Quizzes", "Labs" }, all.Groups.Select(g => g.Name));
        Assert.Equal(new[] { "Exam", "Quiz 1" }, all.Assessments.Select(a => a.Name));
        Assert.Equal(quizzes.Id, all.Assessments[1].GroupId);
        Assert.Equal(2.0m, all.Assessments[0].Score);
        Assert.All(all.Assessments, a => Assert.Equal(course, a.CourseId));
    }

    [Fact]
    public async Task UpdateAssessment_ReplacesIt_KeepsPositionWhenOmitted_AndMovesTimestamp()
    {
        var (_, course, _) = await CreateProgrammeAsync();
        var group = await CreateGroupAsync(course);
        var created = await CreateAssessmentAsync(course, "Midterm", 30m);

        var response = await _client.PutAsJsonAsync(Url(course, $"assessments/{created.Id}"), new AssessmentRequestDto
        {
            Name = "  Midterm exam ",
            Weight = 40m,
            Score = 1.7m,
            GroupId = group.Id,
            DueDate = new DateTime(2027, 2, 3, 14, 30, 0),
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = (await response.Content.ReadFromJsonAsync<AssessmentDto>())!;
        Assert.Equal("Midterm exam", updated.Name);
        Assert.Equal(40m, updated.Weight);
        Assert.Equal(1.7m, updated.Score);
        Assert.Equal(group.Id, updated.GroupId);
        Assert.Equal(new DateTime(2027, 2, 3), updated.DueDate); // a date, not a moment
        Assert.Equal(created.SortOrder, updated.SortOrder);
        Assert.Equal(created.CreatedAt, updated.CreatedAt);
        Assert.True(updated.UpdatedAt >= created.UpdatedAt);

        // A PUT with no score and no group replaces those too (it is a replace, not a patch).
        var cleared = (await (await _client.PutAsJsonAsync(Url(course, $"assessments/{created.Id}"),
            new AssessmentRequestDto { Name = "Midterm exam", Weight = 40m, SortOrder = 7 })).Content.ReadFromJsonAsync<AssessmentDto>())!;
        Assert.Null(cleared.Score);
        Assert.Null(cleared.GroupId);
        Assert.Equal(7, cleared.SortOrder);
    }

    [Fact]
    public async Task UpdateAndDeleteGroup_Work_AndDeleteMovesItsAssessmentsToTheTopLevel()
    {
        var (_, course, _) = await CreateProgrammeAsync();
        var group = await CreateGroupAsync(course, "Quizzes", 20m);
        var quiz = await CreateAssessmentAsync(course, "Quiz 1", 1m, groupId: group.Id);

        var renamed = await _client.PutAsJsonAsync(Url(course, $"assessment-groups/{group.Id}"),
            new AssessmentGroupRequestDto { Name = "Weekly quizzes", Weight = 25m });
        Assert.Equal("Weekly quizzes", (await renamed.Content.ReadFromJsonAsync<AssessmentGroupDto>())!.Name);

        Assert.Equal(HttpStatusCode.NoContent, (await _client.DeleteAsync(Url(course, $"assessment-groups/{group.Id}"))).StatusCode);

        var all = (await _client.GetFromJsonAsync<CourseAssessmentsDto>(Url(course)))!;
        Assert.Empty(all.Groups);
        var survivor = Assert.Single(all.Assessments);
        Assert.Equal(quiz.Id, survivor.Id);
        Assert.Null(survivor.GroupId);
    }

    [Fact]
    public async Task DeleteGroup_withDeleteAssessments_RemovesTheMembersToo()
    {
        var (_, course, _) = await CreateProgrammeAsync();
        var group = await CreateGroupAsync(course);
        await CreateAssessmentAsync(course, "Quiz 1", 1m, groupId: group.Id);
        var loose = await CreateAssessmentAsync(course, "Exam", 60m);

        Assert.Equal(HttpStatusCode.NoContent,
            (await _client.DeleteAsync(Url(course, $"assessment-groups/{group.Id}?deleteAssessments=true"))).StatusCode);

        var all = (await _client.GetFromJsonAsync<CourseAssessmentsDto>(Url(course)))!;
        Assert.Empty(all.Groups);
        Assert.Equal(loose.Id, Assert.Single(all.Assessments).Id);
    }

    [Fact]
    public async Task DeleteAssessment_RemovesIt_AndASecondDeleteIs404()
    {
        var (_, course, _) = await CreateProgrammeAsync();
        var exam = await CreateAssessmentAsync(course);

        Assert.Equal(HttpStatusCode.NoContent, (await _client.DeleteAsync(Url(course, $"assessments/{exam.Id}"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.DeleteAsync(Url(course, $"assessments/{exam.Id}"))).StatusCode);
        Assert.Empty((await _client.GetFromJsonAsync<CourseAssessmentsDto>(Url(course)))!.Assessments);
    }

    [Fact]
    public async Task AnAssessment_IsOnlyReachableThroughItsOwnCourse()
    {
        var (_, courseA, courseB) = await CreateProgrammeAsync();
        var exam = await CreateAssessmentAsync(courseA);

        Assert.Equal(HttpStatusCode.NotFound, (await _client.PutAsJsonAsync(Url(courseB, $"assessments/{exam.Id}"),
            new AssessmentRequestDto { Name = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.DeleteAsync(Url(courseB, $"assessments/{exam.Id}"))).StatusCode);
        Assert.Empty((await _client.GetFromJsonAsync<CourseAssessmentsDto>(Url(courseB)))!.Assessments);
    }

    // ── Validation ───────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task InvalidAssessment_Is400WithCodedProblem_ListingEveryError_AndStoresNothing()
    {
        var (_, course, _) = await CreateProgrammeAsync();

        var problem = await ReadProblemAsync(await _client.PostAsJsonAsync(Url(course),
            new AssessmentRequestDto { Name = " ", Weight = -2m, Score = 85m }));

        Assert.Equal("assessment-invalid", problem.GetProperty("type").GetString());
        Assert.Equal(new[] { ("name-empty", "name"), ("weight-negative", "weight"), ("score-out-of-scale", "score") }, Errors(problem));
        Assert.Empty((await _client.GetFromJsonAsync<CourseAssessmentsDto>(Url(course)))!.Assessments);
    }

    [Fact]
    public async Task InvalidGroup_Is400WithCodedProblem()
    {
        var (_, course, _) = await CreateProgrammeAsync();

        var problem = await ReadProblemAsync(await _client.PostAsJsonAsync(Url(course, "assessment-groups"),
            new AssessmentGroupRequestDto { Name = "Quizzes", Weight = AssessmentRules.MaxWeight + 1 }));

        Assert.Equal("assessment-invalid", problem.GetProperty("type").GetString());
        Assert.Equal(new[] { ("weight-too-large", "weight") }, Errors(problem));
    }

    [Fact]
    public async Task UpdateWithAnInvalidScore_Is400_AndKeepsTheStoredRow()
    {
        var (_, course, _) = await CreateProgrammeAsync();
        var exam = await CreateAssessmentAsync(course, score: 2.3m);

        var problem = await ReadProblemAsync(await _client.PutAsJsonAsync(Url(course, $"assessments/{exam.Id}"),
            new AssessmentRequestDto { Name = "Exam", Weight = 60m, Score = 0.5m }));

        Assert.Equal(new[] { ("score-out-of-scale", "score") }, Errors(problem));
        Assert.Equal(2.3m, (await _client.GetFromJsonAsync<CourseAssessmentsDto>(Url(course)))!.Assessments.Single().Score);
    }

    [Fact]
    public async Task ScoreIsCheckedAgainstTheEffectiveScale_TheCoursesOverrideWins()
    {
        var (programId, course, other) = await CreateProgrammeAsync();
        var structure = (await _client.GetFromJsonAsync<StudyProgramStructureDto>($"/api/studyprograms/{programId}/structure"))!;
        var request = new UpdateStudyProgramRequestDto
        {
            Name = structure.Name,
            Version = structure.Version,
            Courses = structure.Courses.Select(c => new UpdateStudyProgramCourseDto
            {
                Id = c.Id,
                Semester = c.Semester,
                Name = c.Name,
                Ects = c.Ects,
                ScaleOverride = c.Id == course ? new CourseScaleOverride(GradeScale.Percentage, 40m) : null,
            }).ToList(),
        };
        (await _client.PutAsJsonAsync($"/api/studyprograms/{programId}", request)).EnsureSuccessStatusCode();

        await CreateAssessmentAsync(course, "Percent exam", 1m, score: 85m);
        var rejected = await _client.PostAsJsonAsync(Url(other), new AssessmentRequestDto { Name = "German exam", Weight = 1m, Score = 85m });
        Assert.Equal(new[] { ("score-out-of-scale", "score") }, Errors(await ReadProblemAsync(rejected)));
        await CreateAssessmentAsync(other, "German exam", 1m, score: 1.3m);
    }

    [Fact]
    public async Task AGroupOfAnotherCourse_IsRefused()
    {
        var (_, courseA, courseB) = await CreateProgrammeAsync();
        var groupOfB = await CreateGroupAsync(courseB);

        var problem = await ReadProblemAsync(await _client.PostAsJsonAsync(Url(courseA),
            new AssessmentRequestDto { Name = "Exam", Weight = 1m, GroupId = groupOfB.Id }));

        Assert.Equal(new[] { ("group-not-in-course", "groupId") }, Errors(problem));
        var update = await _client.PutAsJsonAsync(Url(courseA, $"assessments/{(await CreateAssessmentAsync(courseA)).Id}"),
            new AssessmentRequestDto { Name = "Exam", Weight = 1m, GroupId = 999_999 });
        Assert.Equal(new[] { ("group-not-in-course", "groupId") }, Errors(await ReadProblemAsync(update)));
    }

    [Fact]
    public async Task TheLimitsPerCourse_AreEnforced()
    {
        var (_, course, _) = await CreateProgrammeAsync();
        await _factory.WithDbAsync(async db =>
        {
            var now = DateTime.UtcNow;
            db.AssessmentGroups.AddRange(Enumerable.Range(0, AssessmentRules.MaxGroupsPerCourse).Select(i =>
                new AssessmentGroupEntity { AuthUserId = 1, CourseId = course, Name = $"g{i}", Weight = 1m, SortOrder = i, CreatedAt = now, UpdatedAt = now }));
            db.Assessments.AddRange(Enumerable.Range(0, AssessmentRules.MaxAssessmentsPerCourse).Select(i =>
                new AssessmentEntity { AuthUserId = 1, CourseId = course, Name = $"a{i}", Weight = 1m, SortOrder = i, CreatedAt = now, UpdatedAt = now }));
            await db.SaveChangesAsync();
        });

        var groups = await ReadProblemAsync(await _client.PostAsJsonAsync(Url(course, "assessment-groups"), new AssessmentGroupRequestDto { Name = "one more" }));
        Assert.Equal(new[] { ("too-many-groups", "courseId") }, Errors(groups));
        var assessments = await ReadProblemAsync(await _client.PostAsJsonAsync(Url(course), new AssessmentRequestDto { Name = "one more" }));
        Assert.Equal(new[] { ("too-many-assessments", "courseId") }, Errors(assessments));
    }

    // ── Which course ─────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(999_999_999)]
    [InlineData(1)]
    [InlineData(StudyProgramCatalog.CustomCourseIdOffset)]
    public async Task AnUnknownCourse_Is404_ForEveryEndpoint(int courseId)
    {
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync(Url(courseId))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.PostAsJsonAsync(Url(courseId), new AssessmentRequestDto { Name = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.PutAsJsonAsync(Url(courseId, "assessments/1"), new AssessmentRequestDto { Name = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.DeleteAsync(Url(courseId, "assessments/1"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.PostAsJsonAsync(Url(courseId, "assessment-groups"), new AssessmentGroupRequestDto { Name = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.PutAsJsonAsync(Url(courseId, "assessment-groups/1"), new AssessmentGroupRequestDto { Name = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.DeleteAsync(Url(courseId, "assessment-groups/1"))).StatusCode);
    }

    [Fact]
    public async Task AnotherUsersCourse_IsInvisible_AndTheirRowsCannotBeTouched()
    {
        var other = await ClientForNewUserAsync("Other Person");
        var (_, theirCourse, _) = await CreateProgrammeAsync(other);
        var theirGroup = await CreateGroupAsync(theirCourse, client: other);
        var theirExam = await CreateAssessmentAsync(theirCourse, client: other);
        var (_, myCourse, _) = await CreateProgrammeAsync();

        // Through their course id:
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync(Url(theirCourse))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.PostAsJsonAsync(Url(theirCourse), new AssessmentRequestDto { Name = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.PutAsJsonAsync(Url(theirCourse, $"assessments/{theirExam.Id}"), new AssessmentRequestDto { Name = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.DeleteAsync(Url(theirCourse, $"assessments/{theirExam.Id}"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.DeleteAsync(Url(theirCourse, $"assessment-groups/{theirGroup.Id}"))).StatusCode);
        // Through my own course id with their row ids:
        Assert.Equal(HttpStatusCode.NotFound, (await _client.PutAsJsonAsync(Url(myCourse, $"assessments/{theirExam.Id}"), new AssessmentRequestDto { Name = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.DeleteAsync(Url(myCourse, $"assessment-groups/{theirGroup.Id}"))).StatusCode);
        var withTheirGroup = await _client.PostAsJsonAsync(Url(myCourse), new AssessmentRequestDto { Name = "x", GroupId = theirGroup.Id });
        Assert.Equal(new[] { ("group-not-in-course", "groupId") }, Errors(await ReadProblemAsync(withTheirGroup)));

        // And nothing changed for them.
        var theirs = (await other.GetFromJsonAsync<CourseAssessmentsDto>(Url(theirCourse)))!;
        Assert.Equal(theirExam.Name, Assert.Single(theirs.Assessments).Name);
        Assert.Single(theirs.Groups);
    }

    [Fact]
    public async Task AnArchivedCourse_KeepsItsAssessments_ButTakesNoNewOnes()
    {
        var (programId, course, _) = await CreateProgrammeAsync();
        var group = await CreateGroupAsync(course);
        var exam = await CreateAssessmentAsync(course, score: 1.0m);
        (await _client.PostAsync($"/api/studyprograms/{programId}/courses/{course}/archive", null)).EnsureSuccessStatusCode();

        var all = (await _client.GetFromJsonAsync<CourseAssessmentsDto>(Url(course)))!;
        Assert.Single(all.Assessments);

        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PostAsJsonAsync(Url(course), new AssessmentRequestDto { Name = "new" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PostAsJsonAsync(Url(course, "assessment-groups"), new AssessmentGroupRequestDto { Name = "new" })).StatusCode);
        // Editing what exists stays possible, like every other row of an archived course.
        var edit = await _client.PutAsJsonAsync(Url(course, $"assessments/{exam.Id}"), new AssessmentRequestDto { Name = "Exam", Weight = 1m, Score = 1.3m, GroupId = group.Id });
        Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await _client.DeleteAsync(Url(course, $"assessments/{exam.Id}"))).StatusCode);
    }

    // ── Lifecycle: delete count and hard delete ──────────────────────────────────────────────

    [Fact]
    public async Task ImpactCountsAssessments_AndDeleteWithAllDataRemovesThemOnlyForThatCourse()
    {
        var (programId, courseA, courseB) = await CreateProgrammeAsync();
        var group = await CreateGroupAsync(courseA);
        await CreateAssessmentAsync(courseA, "Exam", 60m, score: 2.0m);
        await CreateAssessmentAsync(courseA, "Quiz", 1m, groupId: group.Id);
        await CreateAssessmentAsync(courseA, "Lab", 1m);
        await CreateAssessmentAsync(courseB, "Other exam", 60m);

        var impact = (await _client.GetFromJsonAsync<StudyProgramCourseImpactDto>($"/api/studyprograms/{programId}/courses/{courseA}/impact"))!;
        Assert.Equal(3, impact.Assessments);
        Assert.Equal(1, impact.AssessmentGroups);
        Assert.Equal(4, impact.Total); // nothing else hangs on this course

        // An archived course keeps them (archive is not delete).
        (await _client.PostAsync($"/api/studyprograms/{programId}/courses/{courseA}/archive", null)).EnsureSuccessStatusCode();
        await _factory.WithDbAsync(async db => Assert.Equal(3, await db.Assessments.CountAsync(a => a.CourseId == courseA)));

        Assert.Equal(HttpStatusCode.OK, (await _client.DeleteAsync($"/api/studyprograms/{programId}/courses/{courseA}")).StatusCode);

        await _factory.WithDbAsync(async db =>
        {
            Assert.Equal(0, await db.Assessments.CountAsync(a => a.CourseId == courseA));
            Assert.Equal(0, await db.AssessmentGroups.CountAsync(g => g.CourseId == courseA));
            Assert.Equal(1, await db.Assessments.CountAsync(a => a.CourseId == courseB));
        });
    }

    // ── Credentials ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AnApiKeySlotWithoutTheScope_IsDenied_AndWritesAreSessionOnly()
    {
        var (_, course, _) = await CreateProgrammeAsync();
        var generated = await _client.PostAsync("/api/settings/ha-api-key/generate", null);
        var key = (await generated.Content.ReadFromJsonAsync<JsonDocument>())!.RootElement.GetProperty("apiKey").GetString()!;
        using var keyClient = ApiKeyTestHelpers.CreateClientWithKey(_factory, key);

        // SessionOnly answers 401 for every credential that is not a sign-in session.
        // The read is open to a key that was granted Assessments.GetAll (AssessmentsReadScopeTests); a
        // key slot without the scope is denied 403, and the writes stay 401 whatever the scope.
        Assert.Equal(HttpStatusCode.Forbidden, (await keyClient.GetAsync(Url(course))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await keyClient.PostAsJsonAsync(Url(course), new AssessmentRequestDto { Name = "x" })).StatusCode);
        using var anonymous = ApiKeyTestHelpers.CreateClientWithKey(_factory, null);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Url(course))).StatusCode);

        await _client.PostAsync("/api/settings/ha-api-key/revoke", null);
    }
}
