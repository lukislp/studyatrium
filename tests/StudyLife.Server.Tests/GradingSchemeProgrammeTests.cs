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
/// The grading scheme of a programme (POST/PUT /api/studyprograms, GET .../structure and .../{id})
/// and the per-course override: storage (NULL = Germany), the PUT semantics (absent = unchanged), the
/// coded 400, the guard that keeps stored assessment scores inside the scale, templates, and the
/// backup round trip. Every test builds its own programme, so the class shares one factory.
/// </summary>
public class GradingSchemeProgrammeTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory;
    private readonly HttpClient _client;

    public GradingSchemeProgrammeTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    /// <summary>A UK-style scheme: percentages, pass 40, first year does not count, classification bands.</summary>
    private static GradingScheme Uk() => new(
        GradeScale.Percentage,
        40m,
        GradeRounding.HalfUp(0),
        PassRule.AverageOnly,
        GradeAggregation.CreditWeightedBy(new SemesterWeight(1, 2, 0m), new SemesterWeight(3, 6, 1m)),
        new[] { new ClassificationBand(70m, "uk.first"), new ClassificationBand(60m, "uk.upper_second") });

    private async Task<StudyProgramStructureDto> CreateProgrammeAsync(GradingScheme? scheme = null)
    {
        var response = await _client.PostAsJsonAsync("/api/studyprograms", new CreateStudyProgramRequestDto
        {
            Name = $"Scheme {Guid.NewGuid():N}",
            GradingScheme = scheme,
            Courses = new() { new() { Semester = 1, Name = "A", Ects = 6 }, new() { Semester = 3, Name = "B", Ects = 6 } },
        });
        response.EnsureSuccessStatusCode();
        var summary = (await response.Content.ReadFromJsonAsync<StudyProgramSummaryDto>())!;
        return await GetStructureAsync(summary.Id);
    }

    private async Task<StudyProgramStructureDto> GetStructureAsync(int id) =>
        (await _client.GetFromJsonAsync<StudyProgramStructureDto>($"/api/studyprograms/{id}/structure"))!;

    /// <summary>The request that changes nothing: the structure as it is, no scheme sent.</summary>
    private static UpdateStudyProgramRequestDto Unchanged(StudyProgramStructureDto s) => new()
    {
        Name = s.Name,
        Version = s.Version,
        Groups = s.Groups.Select(g => new UpdateStudyProgramGroupDto { Id = g.Id, Name = g.Name, EctsQuota = g.EctsQuota }).ToList(),
        Courses = s.Courses.Select(c => new UpdateStudyProgramCourseDto
        {
            Id = c.Id,
            Semester = c.Semester,
            Name = c.Name,
            Code = c.Code,
            Color = c.Color,
            Icon = c.Icon,
            Ects = c.Ects,
            Group = c.Group,
            Topics = c.Topics.Select(t => new StudyProgramTopicEditDto { Name = t }).ToList(),
            ScaleOverride = c.ScaleOverride,
            PassRuleOverride = c.PassRuleOverride,
        }).ToList(),
    };

    private async Task<string?> StoredSchemeJsonAsync(int programId) =>
        await _factory.WithDbAsync(db => db.StudyPrograms.Where(p => p.Id == programId).Select(p => p.GradingSchemeJson).SingleAsync());

    private static async Task<JsonElement> ReadProblemAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonDocument>())!.RootElement.Clone();
    }

    private static List<(string Code, string Field)> Errors(JsonElement problem) =>
        problem.GetProperty("errors").EnumerateArray()
            .Select(e => (e.GetProperty("code").GetString()!, e.GetProperty("field").GetString()!)).ToList();

    // ── Storage ──────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AProgrammeWithoutAScheme_StoresNull_AndReadsAsGermany()
    {
        var s = await CreateProgrammeAsync();

        Assert.Null(await StoredSchemeJsonAsync(s.Id));
        Assert.Equal(GradingPresets.Germany, s.GradingScheme, new GradingSchemeComparer());
        var detail = (await _client.GetFromJsonAsync<StudyProgramDetailDto>($"/api/studyprograms/{s.Id}"))!;
        Assert.Equal(GradingPresets.Germany, detail.GradingScheme, new GradingSchemeComparer());
        Assert.All(s.Courses, c => { Assert.Null(c.ScaleOverride); Assert.Null(c.PassRuleOverride); });
    }

    [Fact]
    public async Task CreateWithAScheme_StoresItWithTheStableIds_AndReturnsItBack()
    {
        var s = await CreateProgrammeAsync(Uk());

        Assert.Equal(Uk(), s.GradingScheme, new GradingSchemeComparer());
        var json = await StoredSchemeJsonAsync(s.Id);
        Assert.NotNull(json);
        // The persisted ids are the stable strings, never enum member names or numbers.
        Assert.Contains("\"kind\":\"percentage\"", json);
        Assert.Contains("\"mode\":\"half_up\"", json);
        Assert.Contains("\"passRule\":\"average_only\"", json);
        Assert.Contains("\"labelKey\":\"uk.first\"", json);
    }

    [Fact]
    public async Task CreateWithAnInvalidScheme_Is400_AndCreatesNothing()
    {
        var programmes = (await _client.GetFromJsonAsync<List<StudyProgramSummaryDto>>("/api/studyprograms"))!.Count;
        var broken = Uk() with { PassMark = 140m };

        var problem = await ReadProblemAsync(await _client.PostAsJsonAsync("/api/studyprograms", new CreateStudyProgramRequestDto
        {
            Name = "Broken scheme",
            GradingScheme = broken,
            Courses = new() { new() { Name = "A" } },
        }));

        Assert.Equal("grading-scheme-invalid", problem.GetProperty("type").GetString());
        Assert.Equal(new[] { ("pass-mark-outside-scale", "gradingScheme.passMark") }, Errors(problem));
        Assert.Equal(programmes, (await _client.GetFromJsonAsync<List<StudyProgramSummaryDto>>("/api/studyprograms"))!.Count);
    }

    // ── PUT semantics ────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Put_WithAScheme_ReplacesIt_AndBumpsTheVersion()
    {
        var s = await CreateProgrammeAsync();
        var request = Unchanged(s);
        request.GradingScheme = Uk();

        var response = await _client.PutAsJsonAsync($"/api/studyprograms/{s.Id}", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var after = (await response.Content.ReadFromJsonAsync<StudyProgramStructureDto>())!;
        Assert.Equal(s.Version + 1, after.Version);
        Assert.Equal(Uk(), after.GradingScheme, new GradingSchemeComparer());
        Assert.Equal(Uk(), (await GetStructureAsync(s.Id)).GradingScheme, new GradingSchemeComparer());
        Assert.Equal(Uk(), (await _client.GetFromJsonAsync<StudyProgramDetailDto>($"/api/studyprograms/{s.Id}"))!.GradingScheme, new GradingSchemeComparer());
    }

    [Fact]
    public async Task Put_WithoutAScheme_LeavesTheStoredSchemeUnchanged()
    {
        var s = await CreateProgrammeAsync(Uk());
        var stored = await StoredSchemeJsonAsync(s.Id);
        var rename = Unchanged(s);
        rename.Name = s.Name + " renamed";
        rename.GradingScheme = null;

        (await _client.PutAsJsonAsync($"/api/studyprograms/{s.Id}", rename)).EnsureSuccessStatusCode();

        Assert.Equal(stored, await StoredSchemeJsonAsync(s.Id));
        Assert.Equal(Uk(), (await GetStructureAsync(s.Id)).GradingScheme, new GradingSchemeComparer());
    }

    [Fact]
    public async Task Put_WithTheGermanyPreset_ReturnsTheProgrammeToGermany()
    {
        var s = await CreateProgrammeAsync(Uk());
        var reset = Unchanged(s);
        reset.GradingScheme = GradingPresets.Germany;

        (await _client.PutAsJsonAsync($"/api/studyprograms/{s.Id}", reset)).EnsureSuccessStatusCode();

        Assert.Equal(GradingPresets.Germany, (await GetStructureAsync(s.Id)).GradingScheme, new GradingSchemeComparer());
    }

    [Fact]
    public async Task Put_WithAnInvalidScheme_Is400WithCodes_AndChangesNothing()
    {
        var s = await CreateProgrammeAsync(Uk());
        var stored = await StoredSchemeJsonAsync(s.Id);
        var request = Unchanged(s);
        request.Name = "Must not be saved";
        request.GradingScheme = Uk() with
        {
            PassMark = -3m,
            Rounding = new GradeRounding(RoundingMode.HalfUp, 9),
            Bands = new[] { new ClassificationBand(70m, "Bad Key") },
        };

        var problem = await ReadProblemAsync(await _client.PutAsJsonAsync($"/api/studyprograms/{s.Id}", request));

        Assert.Equal("grading-scheme-invalid", problem.GetProperty("type").GetString());
        Assert.Equal(
            new[]
            {
                ("pass-mark-outside-scale", "gradingScheme.passMark"),
                ("rounding-decimals-out-of-range", "gradingScheme.rounding.decimals"),
                ("band-label-key-invalid", "gradingScheme.bands[0].labelKey"),
            },
            Errors(problem));
        var after = await GetStructureAsync(s.Id);
        Assert.Equal(s.Version, after.Version);
        Assert.Equal(s.Name, after.Name);
        Assert.Equal(stored, await StoredSchemeJsonAsync(s.Id));
    }

    [Fact]
    public async Task Put_WithAnUnknownEnumId_IsRejectedBeforeItReachesTheService()
    {
        var s = await CreateProgrammeAsync();
        var json = JsonSerializer.Serialize(Unchanged(s), JsonSerializerOptions.Web);
        var node = System.Text.Json.Nodes.JsonNode.Parse(json)!;
        node["gradingScheme"] = System.Text.Json.Nodes.JsonNode.Parse(
            """{"scale":{"kind":"letter_grade","min":0,"max":4,"higherIsBetter":true},"passMark":2,"rounding":{"mode":"none","decimals":0},"passRule":"average_only","aggregation":{"kind":"credit_weighted","periodWeights":[]},"bands":[]}""");

        var response = await _client.PutAsync($"/api/studyprograms/{s.Id}", JsonContent.Create(node));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(s.Version, (await GetStructureAsync(s.Id)).Version);
    }

    [Fact]
    public async Task AStaleVersion_Is409_BeforeTheSchemeIsLookedAt()
    {
        var s = await CreateProgrammeAsync();
        var request = Unchanged(s);
        request.Version = s.Version + 5;
        request.GradingScheme = Uk() with { PassMark = 999m };

        Assert.Equal(HttpStatusCode.Conflict, (await _client.PutAsJsonAsync($"/api/studyprograms/{s.Id}", request)).StatusCode);
    }

    // ── Per-course override ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ACourseOverride_RoundTripsThroughPut_AndAnExplicitClearRemovesIt()
    {
        var s = await CreateProgrammeAsync();
        var request = Unchanged(s);
        request.Courses[1].ScaleOverride = new CourseScaleOverride(GradeScale.Percentage, 40m);
        request.Courses[1].PassRuleOverride = PassRule.EveryAssessment;
        request.Courses[0].PassRuleOverride = PassRule.EveryAssessment;

        var after = (await (await _client.PutAsJsonAsync($"/api/studyprograms/{s.Id}", request)).Content.ReadFromJsonAsync<StudyProgramStructureDto>())!;

        var first = after.Courses.Single(c => c.Id == s.Courses[0].Id);
        var second = after.Courses.Single(c => c.Id == s.Courses[1].Id);
        Assert.Null(first.ScaleOverride);
        Assert.Equal(PassRule.EveryAssessment, first.PassRuleOverride);
        Assert.Equal(new CourseScaleOverride(GradeScale.Percentage, 40m), second.ScaleOverride);
        Assert.Equal(PassRule.EveryAssessment, second.PassRuleOverride);
        // The scale override is stored with the stable ids, too.
        var json = await _factory.WithDbAsync(db => db.CustomCourses.Where(c => c.Name == "B" && c.StudyProgramId == s.Id).Select(c => c.GradingOverrideJson).SingleAsync());
        Assert.Contains("\"kind\":\"percentage\"", json);
        Assert.Contains("\"passRule\":\"every_assessment\"", json);

        // Only the explicit clear signal removes them.
        var cleared = Unchanged(after);
        cleared.Courses.ForEach(c => { c.ScaleOverride = null; c.PassRuleOverride = null; c.ClearGradingOverride = true; });
        var final = (await (await _client.PutAsJsonAsync($"/api/studyprograms/{s.Id}", cleared)).Content.ReadFromJsonAsync<StudyProgramStructureDto>())!;
        Assert.All(final.Courses, c => { Assert.Null(c.ScaleOverride); Assert.Null(c.PassRuleOverride); });
        Assert.All(await _factory.WithDbAsync(db => db.CustomCourses.Where(c => c.StudyProgramId == s.Id).Select(c => c.GradingOverrideJson).ToListAsync()), Assert.Null);
    }

    [Fact]
    public async Task APutWithoutTheOverrideFields_KeepsAnExistingOverride()
    {
        // An older client (bundled in the store apps) does not know the fields: its PUT must not wipe them.
        var s = await CreateProgrammeAsync();
        var set = Unchanged(s);
        set.Courses[1].ScaleOverride = new CourseScaleOverride(GradeScale.Percentage, 40m);
        set.Courses[1].PassRuleOverride = PassRule.EveryAssessment;
        (await _client.PutAsJsonAsync($"/api/studyprograms/{s.Id}", set)).EnsureSuccessStatusCode();

        var oldClientBody = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(Unchanged(await GetStructureAsync(s.Id)), new JsonSerializerOptions(JsonSerializerDefaults.Web)))!;
        foreach (var course in oldClientBody["courses"]!.AsArray())
        {
            course!.AsObject().Remove("scaleOverride");
            course.AsObject().Remove("passRuleOverride");
            course.AsObject().Remove("clearGradingOverride");
        }
        var response = await _client.PutAsync($"/api/studyprograms/{s.Id}", JsonContent.Create(oldClientBody));
        response.EnsureSuccessStatusCode();

        var kept = (await GetStructureAsync(s.Id)).Courses.Single(c => c.Id == s.Courses[1].Id);
        Assert.Equal(new CourseScaleOverride(GradeScale.Percentage, 40m), kept.ScaleOverride);
        Assert.Equal(PassRule.EveryAssessment, kept.PassRuleOverride);
    }

    [Fact]
    public async Task ANewCourseOverride_ReplacesTheStoredOne_OnlyForThePartsSent()
    {
        var s = await CreateProgrammeAsync();
        var first = Unchanged(s);
        first.Courses[1].ScaleOverride = new CourseScaleOverride(GradeScale.Percentage, 40m);
        first.Courses[1].PassRuleOverride = PassRule.EveryAssessment;
        (await _client.PutAsJsonAsync($"/api/studyprograms/{s.Id}", first)).EnsureSuccessStatusCode();

        var second = Unchanged(await GetStructureAsync(s.Id));
        second.Courses[1].ScaleOverride = new CourseScaleOverride(GradeScale.Percentage, 60m);
        second.Courses[1].PassRuleOverride = null;
        (await _client.PutAsJsonAsync($"/api/studyprograms/{s.Id}", second)).EnsureSuccessStatusCode();

        var course = (await GetStructureAsync(s.Id)).Courses.Single(c => c.Id == s.Courses[1].Id);
        Assert.Equal(new CourseScaleOverride(GradeScale.Percentage, 60m), course.ScaleOverride);
        Assert.Equal(PassRule.EveryAssessment, course.PassRuleOverride);
    }

    [Fact]
    public async Task AnInvalidCourseOverride_Is400WithTheCoursesField()
    {
        var s = await CreateProgrammeAsync();
        var request = Unchanged(s);
        request.Courses[1].ScaleOverride = new CourseScaleOverride(GradeScale.Percentage, 140m);

        var problem = await ReadProblemAsync(await _client.PutAsJsonAsync($"/api/studyprograms/{s.Id}", request));

        Assert.Equal("grading-scheme-invalid", problem.GetProperty("type").GetString());
        Assert.Equal(new[] { ("pass-mark-outside-scale", "courses[1].scaleOverride.passMark") }, Errors(problem));
        Assert.Equal(s.Version, (await GetStructureAsync(s.Id)).Version);
    }

    // ── Scores stay inside the scale ─────────────────────────────────────────────────────────

    private async Task SetFinalGradeAsync(int course, decimal? grade) =>
        (await _client.PutAsJsonAsync($"/api/coursegoals/{course}",
            new CourseGoalDto { CourseId = course, CourseName = "x", Grade = grade, CompletedAt = DateTime.UtcNow })).EnsureSuccessStatusCode();

    [Fact]
    public async Task ChangingTheScaleUnderAStoredFinalGrade_IsRefused_UntilTheGradeIsGone()
    {
        var s = await CreateProgrammeAsync(Uk());
        var course = s.Courses[0].Id;
        var other = s.Courses[1].Id;
        await SetFinalGradeAsync(course, 64m);
        await SetFinalGradeAsync(other, 70m);
        var request = Unchanged(s);
        request.GradingScheme = GradingPresets.Germany; // 64 % is no German grade

        var problem = await ReadProblemAsync(await _client.PutAsJsonAsync($"/api/studyprograms/{s.Id}", request));

        // Same refusal as for assessment scores (a 400 problem naming the course), with the code of the final grade.
        Assert.Equal("assessment-scores-out-of-scale", problem.GetProperty("type").GetString());
        Assert.Equal(new[] { ("final-grade-out-of-scale", $"courses.{course}"), ("final-grade-out-of-scale", $"courses.{other}") }, Errors(problem));
        Assert.Equal(GradingSchemeStore.Serialize(Uk()), await StoredSchemeJsonAsync(s.Id));
        Assert.Equal(s.Version, (await GetStructureAsync(s.Id)).Version);

        // Clearing the grades lets the switch through.
        await SetFinalGradeAsync(course, null);
        await SetFinalGradeAsync(other, null);
        var cleared = Unchanged(await GetStructureAsync(s.Id));
        cleared.GradingScheme = GradingPresets.Germany;
        (await _client.PutAsJsonAsync($"/api/studyprograms/{s.Id}", cleared)).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task AFinalGradeThatIsStillInsideTheNewScale_DoesNotBlockTheChange()
    {
        // As with assessment scores, only a value outside the new range is refused: a German 1.7 is a valid percentage.
        var s = await CreateProgrammeAsync();
        await SetFinalGradeAsync(s.Courses[0].Id, 1.7m);
        var request = Unchanged(s);
        request.GradingScheme = Uk();

        (await _client.PutAsJsonAsync($"/api/studyprograms/{s.Id}", request)).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task TheCoursesOwnOverride_KeepsItsFinalGradeValid_AndRemovingItIsRefused()
    {
        var s = await CreateProgrammeAsync(Uk());
        var course = s.Courses[0].Id;
        await SetFinalGradeAsync(course, 64m);
        var toGerman = Unchanged(s);
        toGerman.GradingScheme = GradingPresets.Germany;
        Assert.Equal("assessment-scores-out-of-scale", (await ReadProblemAsync(await _client.PutAsJsonAsync($"/api/studyprograms/{s.Id}", toGerman))).GetProperty("type").GetString());

        // The course keeps its percentage scale with an override of its own: the switch goes through ...
        toGerman.Courses.Single(c => c.Id == course).ScaleOverride = new CourseScaleOverride(GradeScale.Percentage, 40m);
        (await _client.PutAsJsonAsync($"/api/studyprograms/{s.Id}", toGerman)).EnsureSuccessStatusCode();

        // ... and removing that override again is refused for the same reason.
        var drop = Unchanged(await GetStructureAsync(s.Id));
        var dropped = drop.Courses.Single(c => c.Id == course);
        dropped.ScaleOverride = null;
        dropped.ClearGradingOverride = true;
        var problem = await ReadProblemAsync(await _client.PutAsJsonAsync($"/api/studyprograms/{s.Id}", drop));
        Assert.Equal(new[] { ("final-grade-out-of-scale", $"courses.{course}") }, Errors(problem));
    }

    [Fact]
    public async Task ScoresAndFinalGradesOutOfScale_AreBothNamed()
    {
        var s = await CreateProgrammeAsync(Uk());
        var course = s.Courses[0].Id;
        var other = s.Courses[1].Id;
        var created = await _client.PostAsJsonAsync($"/api/courses/{course}/assessments", new AssessmentRequestDto { Name = "Exam", Weight = 1m, Score = 85m });
        created.EnsureSuccessStatusCode();
        await SetFinalGradeAsync(other, 70m);
        var back = Unchanged(s);
        back.GradingScheme = GradingPresets.Germany;

        var problem = await ReadProblemAsync(await _client.PutAsJsonAsync($"/api/studyprograms/{s.Id}", back));

        Assert.Equal(new[] { ("assessment-score-out-of-scale", $"courses.{course}"), ("final-grade-out-of-scale", $"courses.{other}") }, Errors(problem));
        // The assessment is removed again: the export round-trip test in this class counts on none being left.
        var exam = (await _client.GetFromJsonAsync<CourseAssessmentsDto>($"/api/courses/{course}/assessments"))!.Assessments.Single();
        (await _client.DeleteAsync($"/api/courses/{course}/assessments/{exam.Id}")).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task ChangingTheScaleUnderStoredScores_IsRefused_UntilTheScoresAreGone()
    {
        var s = await CreateProgrammeAsync();
        var course = s.Courses[0].Id;
        (await _client.PostAsJsonAsync($"/api/courses/{course}/assessments", new AssessmentRequestDto { Name = "Exam", Weight = 1m, Score = 1.7m })).EnsureSuccessStatusCode();
        var request = Unchanged(s);
        request.GradingScheme = Uk(); // percentages: 1.7 is a valid percentage, so this one is fine

        (await _client.PutAsJsonAsync($"/api/studyprograms/{s.Id}", request)).EnsureSuccessStatusCode();

        // Now a score that only exists on the percentage scale, and a switch back to German grades.
        var exam = (await _client.GetFromJsonAsync<CourseAssessmentsDto>($"/api/courses/{course}/assessments"))!.Assessments.Single();
        (await _client.PutAsJsonAsync($"/api/courses/{course}/assessments/{exam.Id}", new AssessmentRequestDto { Name = "Exam", Weight = 1m, Score = 85m })).EnsureSuccessStatusCode();
        var back = Unchanged(await GetStructureAsync(s.Id));
        back.GradingScheme = GradingPresets.Germany;

        var problem = await ReadProblemAsync(await _client.PutAsJsonAsync($"/api/studyprograms/{s.Id}", back));

        Assert.Equal("assessment-scores-out-of-scale", problem.GetProperty("type").GetString());
        Assert.Equal(new[] { ("assessment-score-out-of-scale", $"courses.{course}") }, Errors(problem));
        Assert.Equal(Uk(), (await GetStructureAsync(s.Id)).GradingScheme, new GradingSchemeComparer());

        // The course's own override keeps its scores valid, so with it the switch goes through ...
        back = Unchanged(await GetStructureAsync(s.Id));
        back.GradingScheme = GradingPresets.Germany;
        back.Courses.Single(c => c.Id == course).ScaleOverride = new CourseScaleOverride(GradeScale.Percentage, 40m);
        (await _client.PutAsJsonAsync($"/api/studyprograms/{s.Id}", back)).EnsureSuccessStatusCode();

        // ... and removing that override again is refused for the same reason.
        var drop = Unchanged(await GetStructureAsync(s.Id));
        var dropped = drop.Courses.Single(c => c.Id == course);
        dropped.ScaleOverride = null;
        dropped.ClearGradingOverride = true;
        Assert.Equal("assessment-scores-out-of-scale", (await ReadProblemAsync(await _client.PutAsJsonAsync($"/api/studyprograms/{s.Id}", drop))).GetProperty("type").GetString());
    }

    // ── Templates ────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void EveryTemplate_CarriesAValidScheme_AndTheBuiltInOneIsGermany()
    {
        Assert.Equal(GradingPresets.Germany, StudyProgramTemplates.AppliedAi.Scheme, new GradingSchemeComparer());
        Assert.All(StudyProgramTemplates.All, t => Assert.Empty(GradingSchemeRules.Validate(t.Scheme)));
        Assert.Equal(StudyProgramTemplates.AppliedAi.Scheme, StudyProgramTemplates.AppliedAi.ToCreateRequest().GradingScheme, new GradingSchemeComparer());
    }

    [Fact]
    public async Task StartingFromATemplate_StoresTheTemplatesScheme_AsTheProgrammesOwnCopy()
    {
        var response = await _client.PostAsJsonAsync("/api/studyprograms/from-template",
            new CreateStudyProgramFromTemplateRequestDto { TemplateKey = StudyProgramTemplates.AppliedAiKey });
        response.EnsureSuccessStatusCode();
        var created = (await response.Content.ReadFromJsonAsync<StudyProgramSummaryDto>())!;

        var json = await StoredSchemeJsonAsync(created.Id);
        Assert.NotNull(json);
        Assert.Equal(GradingPresets.Germany, GradingSchemeStore.ReadScheme(json), new GradingSchemeComparer());
        Assert.Equal(GradingPresets.Germany, (await GetStructureAsync(created.Id)).GradingScheme, new GradingSchemeComparer());
    }

    // ── Backup ───────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task TheExport_CarriesSchemeAndOverrides_AndAnImportRestoresThem()
    {
        var s = await CreateProgrammeAsync(Uk());
        var edit = Unchanged(s);
        edit.Courses[1].ScaleOverride = new CourseScaleOverride(GradeScale.Points(0, 15, true), 5m);
        edit.Courses[1].PassRuleOverride = PassRule.EveryAssessment;
        (await _client.PutAsJsonAsync($"/api/studyprograms/{s.Id}", edit)).EnsureSuccessStatusCode();
        var courseName = s.Courses[1].Name;

        var exportResponse = await _client.GetAsync("/api/backup/export");
        exportResponse.EnsureSuccessStatusCode();
        var export = (await exportResponse.Content.ReadFromJsonAsync<PersonalDataExportDto>())!;
        var exportedProgramme = export.StudyPrograms.Single(p => p.Name == s.Name);
        Assert.Equal(Uk(), exportedProgramme.GradingScheme, new GradingSchemeComparer());
        var exportedCourse = export.CustomCourses.Single(c => c.StudyProgramId == exportedProgramme.Id && c.Name == courseName);
        Assert.Equal(new CourseScaleOverride(GradeScale.Points(0, 15, true), 5m), exportedCourse.ScaleOverride);
        Assert.Equal(PassRule.EveryAssessment, exportedCourse.PassRuleOverride);

        // An assessment created after the export is not in the file.
        var course = s.Courses[1].Id;
        (await _client.PostAsJsonAsync($"/api/courses/{course}/assessments", new AssessmentRequestDto { Name = "Exam", Weight = 1m, Score = 10m })).EnsureSuccessStatusCode();

        var import = await _client.PostAsJsonAsync("/api/backup/import-json", (BackupExportDto)export);
        Assert.Equal(HttpStatusCode.OK, import.StatusCode);

        var restored = (await _client.GetFromJsonAsync<List<StudyProgramSummaryDto>>("/api/studyprograms"))!.Single(p => p.Name == s.Name);
        var structure = await GetStructureAsync(restored.Id);
        Assert.Equal(Uk(), structure.GradingScheme, new GradingSchemeComparer());
        var restoredCourse = structure.Courses.Single(c => c.Name == courseName);
        Assert.Equal(new CourseScaleOverride(GradeScale.Points(0, 15, true), 5m), restoredCourse.ScaleOverride);
        Assert.Equal(PassRule.EveryAssessment, restoredCourse.PassRuleOverride);
        // The import replaces the user's rows, so the stray assessment is gone and the course starts without one.
        await _factory.WithDbAsync(async db =>
        {
            Assert.Equal(0, await db.Assessments.CountAsync());
            Assert.Equal(0, await db.AssessmentGroups.CountAsync());
        });
    }

    [Fact]
    public async Task AnOldBackupWithoutSchemeFields_StillImports_AndReadsAsGermany()
    {
        var s = await CreateProgrammeAsync();
        var export = (await (await _client.GetAsync("/api/backup/export")).Content.ReadFromJsonAsync<JsonDocument>())!;
        // Strip the new fields: this is what a file from before schemes looks like.
        var node = System.Text.Json.Nodes.JsonNode.Parse(export.RootElement.GetRawText())!;
        foreach (var programme in node["studyPrograms"]!.AsArray()) programme!.AsObject().Remove("gradingScheme");
        foreach (var course in node["customCourses"]!.AsArray())
        {
            course!.AsObject().Remove("scaleOverride");
            course.AsObject().Remove("passRuleOverride");
        }
        node.AsObject().Remove("assessmentGroups");
        node.AsObject().Remove("assessments");

        var import = await _client.PostAsync("/api/backup/import-json", JsonContent.Create(node));

        Assert.Equal(HttpStatusCode.OK, import.StatusCode);
        var restored = (await _client.GetFromJsonAsync<List<StudyProgramSummaryDto>>("/api/studyprograms"))!.Single(p => p.Name == s.Name);
        Assert.Equal(GradingPresets.Germany, (await GetStructureAsync(restored.Id)).GradingScheme, new GradingSchemeComparer());
    }

    [Fact]
    public async Task AnImportedSchemeThatBreaksTheRules_IsDroppedInsteadOfPoisoningTheProgramme()
    {
        var s = await CreateProgrammeAsync();
        var export = (await (await _client.GetAsync("/api/backup/export")).Content.ReadFromJsonAsync<PersonalDataExportDto>())!;
        export.StudyPrograms.Single(p => p.Name == s.Name).GradingScheme = Uk() with { PassMark = 500m };
        export.CustomCourses.First(c => c.StudyProgramId == export.StudyPrograms.Single(p => p.Name == s.Name).Id)
            .ScaleOverride = new CourseScaleOverride(GradeScale.Percentage, 500m);

        var import = await _client.PostAsJsonAsync("/api/backup/import-json", (BackupExportDto)export);

        Assert.Equal(HttpStatusCode.OK, import.StatusCode);
        var restored = (await _client.GetFromJsonAsync<List<StudyProgramSummaryDto>>("/api/studyprograms"))!.Single(p => p.Name == s.Name);
        var structure = await GetStructureAsync(restored.Id);
        Assert.Equal(GradingPresets.Germany, structure.GradingScheme, new GradingSchemeComparer());
        Assert.All(structure.Courses, c => Assert.Null(c.ScaleOverride));
        var counts = (await import.Content.ReadFromJsonAsync<BackupImportResponseDto>())!;
        Assert.Equal(1, counts.Dropped["customCourseGradingOverrides"]);
    }

    [Fact]
    public async Task TheExport_ListsAssessmentsAndGroups_ForTheDataSubject()
    {
        var s = await CreateProgrammeAsync();
        var course = s.Courses[0].Id;
        var group = (await (await _client.PostAsJsonAsync($"/api/courses/{course}/assessment-groups",
            new AssessmentGroupRequestDto { Name = "Quizzes", Weight = 20m })).Content.ReadFromJsonAsync<AssessmentGroupDto>())!;
        (await _client.PostAsJsonAsync($"/api/courses/{course}/assessments",
            new AssessmentRequestDto { Name = "Quiz 1", Weight = 1m, Score = 2.0m, GroupId = group.Id })).EnsureSuccessStatusCode();

        var export = (await (await _client.GetAsync("/api/backup/export")).Content.ReadFromJsonAsync<PersonalDataExportDto>())!;

        Assert.Equal("Quizzes", export.AssessmentGroups.Single(g => g.CourseId == course).Name);
        var quiz = export.Assessments.Single(a => a.CourseId == course);
        Assert.Equal(2.0m, quiz.Score);
        Assert.Equal(group.Id, quiz.GroupId);
    }

    /// <summary>Value comparison of two schemes (the records hold lists, which compare by reference).</summary>
    private sealed class GradingSchemeComparer : IEqualityComparer<GradingScheme?>
    {
        public bool Equals(GradingScheme? x, GradingScheme? y) =>
            x is not null && y is not null && GradingSchemeStore.Serialize(x) == GradingSchemeStore.Serialize(y);

        public int GetHashCode(GradingScheme? obj) => obj is null ? 0 : GradingSchemeStore.Serialize(obj).GetHashCode();
    }
}
