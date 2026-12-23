// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using StudyLife.Server.Services;
using StudyLife.Shared;
using StudyLife.Shared.Grading;

namespace StudyLife.Server.Tests;

/// <summary>
/// The grading data in the backup (export format 3): assessment groups and assessments next to the
/// programme scheme and the course overrides. Covers the lossless round trip including the
/// computed grades, the remapping of the group reference and the course reference to the freshly
/// assigned ids, tolerant handling of invalid rows, files from before grading schemes, and the
/// full-replace semantics. Own class (own factory): every test wipes and restores the seeded user's data.
/// </summary>
public class BackupImportGradingTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory;
    private readonly HttpClient _client;

    public BackupImportGradingTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    private static GradingScheme Uk() => new(
        GradeScale.Percentage,
        40m,
        GradeRounding.HalfUp(0),
        PassRule.AverageOnly,
        GradeAggregation.CreditWeightedBy(new SemesterWeight(1, 2, 0m), new SemesterWeight(3, 6, 1m)),
        new[] { new ClassificationBand(70m, "uk.first"), new ClassificationBand(60m, "uk.upper_second") });

    private async Task<StudyProgramStructureDto> CreateProgrammeAsync(GradingScheme? scheme)
    {
        var response = await _client.PostAsJsonAsync("/api/studyprograms", new CreateStudyProgramRequestDto
        {
            Name = $"Grades {Guid.NewGuid():N}",
            GradingScheme = scheme,
            Courses = new() { new() { Semester = 3, Name = "Alpha", Ects = 6 }, new() { Semester = 3, Name = "Beta", Ects = 4 } },
        });
        response.EnsureSuccessStatusCode();
        var summary = (await response.Content.ReadFromJsonAsync<StudyProgramSummaryDto>())!;
        return await GetStructureAsync(summary.Id);
    }

    private async Task<StudyProgramStructureDto> GetStructureAsync(int id) =>
        (await _client.GetFromJsonAsync<StudyProgramStructureDto>($"/api/studyprograms/{id}/structure"))!;

    private async Task<int> AddGroupAsync(int course, string name, decimal weight) =>
        (await (await _client.PostAsJsonAsync($"/api/courses/{course}/assessment-groups",
            new AssessmentGroupRequestDto { Name = name, Weight = weight })).Content.ReadFromJsonAsync<AssessmentGroupDto>())!.Id;

    private async Task AddAssessmentAsync(int course, string name, decimal weight, decimal? score, int? groupId = null, DateTime? due = null) =>
        (await _client.PostAsJsonAsync($"/api/courses/{course}/assessments",
            new AssessmentRequestDto { Name = name, Weight = weight, Score = score, GroupId = groupId, DueDate = due })).EnsureSuccessStatusCode();

    /// <summary>Course name -> (effective grade, source, provisional, share graded) of the programme as the server calculates it.</summary>
    private async Task<Dictionary<string, (decimal? Grade, string Source, bool Provisional, decimal Share)>> GradesByCourseAsync(string programmeName)
    {
        var programme = (await _client.GetFromJsonAsync<List<StudyProgramSummaryDto>>("/api/studyprograms"))!.Single(p => p.Name == programmeName);
        var structure = await GetStructureAsync(programme.Id);
        var context = await _factory.WithDbAsync(db => new GradingContextLoader(db).LoadAsync(programme.Id));
        var courses = structure.Courses.Select(c => new CourseDto { Id = c.Id, Semester = c.Semester, Name = c.Name, Ects = c.Ects }).ToList();
        var grades = ProgrammeGrades.Calculate(Array.Empty<CourseGoalDto>(), courses, context);
        var names = structure.Courses.ToDictionary(c => c.Id, c => c.Name);
        return grades.ToCourseGradeDtos().ToDictionary(g => names[g.CourseId],
            g => (g.EffectiveGrade, g.GradeSource, g.IsProvisional, g.GradedShare));
    }

    private async Task<PersonalDataExportDto> ExportAsync() =>
        (await (await _client.GetAsync("/api/backup/export")).Content.ReadFromJsonAsync<PersonalDataExportDto>())!;

    private async Task<BackupImportResponseDto> ImportAsync(BackupExportDto file)
    {
        var response = await _client.PostAsJsonAsync("/api/backup/import-json", file);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<BackupImportResponseDto>())!;
    }

    [Fact]
    public async Task AFreeTextBand_SurvivesExportAndImport_AsTyped()
    {
        var scheme = Uk() with
        {
            Bands = new[] { new ClassificationBand(70m, "uk.first"), ClassificationBand.User(60m, "Zweier: 2:1 – äöü"), ClassificationBand.User(50m, "Pass") },
        };
        var s = await CreateProgrammeAsync(scheme);

        var export = await ExportAsync();
        await ImportAsync(export);

        var after = await ExportAsync();
        var restored = after.StudyPrograms.Single(p => p.Name == s.Name).GradingScheme!;
        Assert.Equal(GradingSchemeStore.Serialize(scheme), GradingSchemeStore.Serialize(restored));
        Assert.Equal(new string?[] { null, "Zweier: 2:1 – äöü", "Pass" }, restored.Bands.Select(b => b.Label));
        Assert.Empty(GradingSchemeRules.Validate(restored));
    }

    [Fact]
    public async Task ExportThenImport_RestoresSchemeOverridesGroupsAssessmentsAndTheComputedGrades()
    {
        var s = await CreateProgrammeAsync(Uk());
        var alpha = s.Courses.Single(c => c.Name == "Alpha").Id;
        var beta = s.Courses.Single(c => c.Name == "Beta").Id;
        var edit = new UpdateStudyProgramRequestDto
        {
            Name = s.Name,
            Version = s.Version,
            Groups = new(),
            Courses = s.Courses.Select(c => new UpdateStudyProgramCourseDto
            {
                Id = c.Id,
                Semester = c.Semester,
                Name = c.Name,
                Code = c.Code,
                Color = c.Color,
                Icon = c.Icon,
                Ects = c.Ects,
                Topics = new(),
                ScaleOverride = c.Name == "Beta" ? new CourseScaleOverride(GradeScale.Points(0, 15, true), 5m) : null,
                PassRuleOverride = c.Name == "Beta" ? PassRule.EveryAssessment : null,
            }).ToList(),
        };
        (await _client.PutAsJsonAsync($"/api/studyprograms/{s.Id}", edit)).EnsureSuccessStatusCode();

        var quizzes = await AddGroupAsync(alpha, "Quizzes", 30m);
        await AddAssessmentAsync(alpha, "Quiz 1", 1m, 70m, quizzes);
        await AddAssessmentAsync(alpha, "Quiz 2", 2m, 55m, quizzes);
        await AddAssessmentAsync(alpha, "Exam", 70m, null, due: new DateTime(2027, 2, 1));
        await AddAssessmentAsync(beta, "Project", 1m, 12m);
        await AddAssessmentAsync(beta, "Oral", 1m, 4m);

        var gradesBefore = await GradesByCourseAsync(s.Name);
        var export = await ExportAsync();
        var counts = await ImportAsync(export);

        // The account also holds what the class's other tests left behind: compare with the file.
        Assert.Equal(export.AssessmentGroups.Count, counts.Imported["assessmentGroups"]);
        Assert.Equal(export.Assessments.Count, counts.Imported["assessments"]);
        Assert.DoesNotContain("assessments", counts.Dropped.Keys);
        Assert.DoesNotContain("assessmentGroups", counts.Dropped.Keys);

        Assert.Equal(gradesBefore, await GradesByCourseAsync(s.Name));
        var after = await ExportAsync();
        Assert.Equal(GradingSchemeStore.Serialize(Uk()),
            GradingSchemeStore.Serialize(after.StudyPrograms.Single(p => p.Name == s.Name).GradingScheme!));
        var betaAfter = after.CustomCourses.Single(c => c.Name == "Beta" && c.StudyProgramId == after.StudyPrograms.Single(p => p.Name == s.Name).Id);
        Assert.Equal(new CourseScaleOverride(GradeScale.Points(0, 15, true), 5m), betaAfter.ScaleOverride);
        Assert.Equal(PassRule.EveryAssessment, betaAfter.PassRuleOverride);

        var alphaAfter = (await GetStructureAsync((await _client.GetFromJsonAsync<List<StudyProgramSummaryDto>>("/api/studyprograms"))!.Single(p => p.Name == s.Name).Id))
            .Courses.Single(c => c.Name == "Alpha").Id;
        var restored = (await _client.GetFromJsonAsync<CourseAssessmentsDto>($"/api/courses/{alphaAfter}/assessments"))!;
        var group = Assert.Single(restored.Groups);
        Assert.Equal(("Quizzes", 30m), (group.Name, group.Weight));
        Assert.Equal(new[] { "Quiz 1", "Quiz 2", "Exam" }, restored.Assessments.Select(a => a.Name));
        Assert.Equal(new decimal?[] { 70m, 55m, null }, restored.Assessments.Select(a => a.Score));
        Assert.Equal(new int?[] { group.Id, group.Id, null }, restored.Assessments.Select(a => a.GroupId));
        Assert.Equal(new DateTime(2027, 2, 1), restored.Assessments[2].DueDate);
        var original = export.Assessments.Single(a => a.Name == "Quiz 1");
        Assert.Equal((original.SortOrder, original.CreatedAt), (restored.Assessments[0].SortOrder, restored.Assessments[0].CreatedAt));
    }

    [Fact]
    public async Task Import_RemapsCourseAndGroupReferences_ToTheNewIds()
    {
        var s = await CreateProgrammeAsync(null);
        var alpha = s.Courses.Single(c => c.Name == "Alpha").Id;
        var beta = s.Courses.Single(c => c.Name == "Beta").Id;
        var g1 = await AddGroupAsync(alpha, "Labs", 10m);
        var g2 = await AddGroupAsync(beta, "Tests", 10m);
        await AddAssessmentAsync(alpha, "Lab 1", 1m, 2.0m, g1);
        await AddAssessmentAsync(beta, "Test 1", 1m, 3.0m, g2);

        // Ids in a file are only labels: give groups and assessments ids that exist nowhere.
        var export = await ExportAsync();
        foreach (var g in export.AssessmentGroups) g.Id += 5000;
        foreach (var a in export.Assessments.Where(a => a.GroupId != null)) { a.Id += 7000; a.GroupId += 5000; }
        // Reverse the file order so the references cannot work by position.
        export.AssessmentGroups.Reverse();
        export.Assessments.Reverse();

        var counts = await ImportAsync(export);
        Assert.DoesNotContain("assessmentGroupRefs", counts.Dropped.Keys);

        await _factory.WithDbAsync(async db =>
        {
            var programme = await db.StudyPrograms.SingleAsync(p => p.Name == s.Name);
            var courses = await db.CustomCourses.Where(c => c.StudyProgramId == programme.Id).ToListAsync();
            var alphaId = StudyProgramCatalog.ToPublicId(courses.Single(c => c.Name == "Alpha").Id);
            var betaId = StudyProgramCatalog.ToPublicId(courses.Single(c => c.Name == "Beta").Id);
            var groups = await db.AssessmentGroups.Where(g => g.CourseId == alphaId || g.CourseId == betaId).ToListAsync();
            var labs = groups.Single(g => g.Name == "Labs");
            var tests = groups.Single(g => g.Name == "Tests");
            Assert.Equal(alphaId, labs.CourseId);
            Assert.Equal(betaId, tests.CourseId);
            var lab = await db.Assessments.SingleAsync(a => a.Name == "Lab 1" && a.CourseId == alphaId);
            var test = await db.Assessments.SingleAsync(a => a.Name == "Test 1" && a.CourseId == betaId);
            Assert.Equal(labs.Id, lab.GroupId);
            Assert.Equal(tests.Id, test.GroupId);
        });
    }

    [Fact]
    public async Task AFileFromBeforeGradingSchemes_ImportsAsBefore_AndReplacesExistingAssessments()
    {
        var s = await CreateProgrammeAsync(null);
        var alpha = s.Courses.Single(c => c.Name == "Alpha").Id;
        await AddAssessmentAsync(alpha, "Old", 1m, 2.0m);

        var node = JsonNode.Parse((await (await _client.GetAsync("/api/backup/export")).Content.ReadAsStringAsync()))!.AsObject();
        node["formatVersion"] = 2;
        node.Remove("assessmentGroups");
        node.Remove("assessments");
        foreach (var p in node["studyPrograms"]!.AsArray()) p!.AsObject().Remove("gradingScheme");

        var response = await _client.PostAsync("/api/backup/import-json", JsonContent.Create(node));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var counts = (await response.Content.ReadFromJsonAsync<BackupImportResponseDto>())!;

        Assert.Equal(0, counts.Imported["assessments"]);
        Assert.Equal(0, counts.Imported["assessmentGroups"]);
        Assert.Empty(counts.Dropped);
        await _factory.WithDbAsync(async db =>
        {
            Assert.Equal(0, await db.Assessments.CountAsync());
            Assert.Equal(0, await db.AssessmentGroups.CountAsync());
            Assert.Null(await db.StudyPrograms.Where(p => p.Name == s.Name).Select(p => p.GradingSchemeJson).SingleAsync());
        });
    }

    [Fact]
    public async Task InvalidGradingRows_AreDroppedAndCounted_TheRestOfTheFileImports()
    {
        var s = await CreateProgrammeAsync(null); // Germany: scores are grades 1.0-5.0
        var alpha = s.Courses.Single(c => c.Name == "Alpha").Id;
        var beta = s.Courses.Single(c => c.Name == "Beta").Id;
        var group = await AddGroupAsync(alpha, "Quizzes", 10m);
        var otherGroup = await AddGroupAsync(beta, "Other", 10m);
        await AddAssessmentAsync(alpha, "Fine", 1m, 2.0m, group);
        await AddAssessmentAsync(alpha, "BadScore", 1m, 2.0m);
        await AddAssessmentAsync(alpha, "BadWeight", 1m, 2.0m);
        await AddAssessmentAsync(alpha, "WrongGroup", 1m, 2.0m);
        await AddAssessmentAsync(alpha, "Dangling", 1m, 2.0m);

        var export = await ExportAsync();
        export.Assessments.Single(a => a.Name == "BadScore").Score = 85m;      // outside the German scale
        export.Assessments.Single(a => a.Name == "BadWeight").Weight = -1m;
        export.Assessments.Single(a => a.Name == "WrongGroup").GroupId = otherGroup; // a group of another course
        export.Assessments.Single(a => a.Name == "Dangling").GroupId = 424242;       // a group nobody knows
        export.AssessmentGroups.Add(new AssessmentGroupDto { Id = 9001, CourseId = alpha, Name = " ", Weight = 1m });
        export.AssessmentGroups.Add(new AssessmentGroupDto { Id = 9002, CourseId = 987654, Name = "Orphan", Weight = 1m });
        export.Assessments.Add(new AssessmentDto { Id = 9003, CourseId = 987654, Name = "Orphan", Weight = 1m });

        var counts = await ImportAsync(export);

        Assert.Equal(2, counts.Dropped["assessmentGroups"]);
        Assert.Equal(3, counts.Dropped["assessments"]);
        Assert.Equal(2, counts.Dropped["assessmentGroupRefs"]);
        Assert.Equal(export.AssessmentGroups.Count - 2, counts.Imported["assessmentGroups"]);
        Assert.Equal(export.Assessments.Count - 3, counts.Imported["assessments"]);
        await _factory.WithDbAsync(async db =>
        {
            var names = await db.Assessments.Select(a => a.Name).ToListAsync();
            Assert.Equal(new[] { "Dangling", "Fine", "WrongGroup" },
                names.Where(n => n is "Dangling" or "Fine" or "WrongGroup" or "BadScore" or "BadWeight" or "Orphan").OrderBy(n => n));
            Assert.Null((await db.Assessments.SingleAsync(a => a.Name == "WrongGroup")).GroupId);
            Assert.Null((await db.Assessments.SingleAsync(a => a.Name == "Dangling")).GroupId);
            Assert.NotNull((await db.Assessments.SingleAsync(a => a.Name == "Fine")).GroupId);
        });
    }

    [Fact]
    public async Task AFinalGradeOutsideTheCoursesScale_IsClearedAndCounted_TheGoalIsKept()
    {
        // A UK programme (0-100) with a course of its own German scale, and a German programme.
        var uk = await CreateProgrammeAsync(Uk());
        var german = await CreateProgrammeAsync(null);
        var percentCourse = uk.Courses.Single(c => c.Name == "Alpha").Id;
        var germanScaled = uk.Courses.Single(c => c.Name == "Beta").Id;
        var germanCourse = german.Courses.Single(c => c.Name == "Alpha").Id;
        var germanCourse2 = german.Courses.Single(c => c.Name == "Beta").Id;
        var edit = new UpdateStudyProgramRequestDto
        {
            Name = uk.Name,
            Version = uk.Version,
            Groups = new(),
            Courses = uk.Courses.Select(c => new UpdateStudyProgramCourseDto
            {
                Id = c.Id,
                Semester = c.Semester,
                Name = c.Name,
                Code = c.Code,
                Color = c.Color,
                Icon = c.Icon,
                Ects = c.Ects,
                Topics = new(),
                ScaleOverride = c.Name == "Beta" ? new CourseScaleOverride(GradeScale.German, 4.0m) : null,
            }).ToList(),
        };
        (await _client.PutAsJsonAsync($"/api/studyprograms/{uk.Id}", edit)).EnsureSuccessStatusCode();
        foreach (var course in new[] { percentCourse, germanScaled, germanCourse, germanCourse2 })
            (await _client.PutAsJsonAsync($"/api/coursegoals/{course}", new CourseGoalDto
            {
                CourseId = course,
                CourseName = "x",
                Grade = 2.0m,
                CompletionNote = "kept",
                CompletedAt = DateTime.UtcNow,
            })).EnsureSuccessStatusCode();

        var export = await ExportAsync();
        export.CourseGoals.Single(g => g.CourseId == percentCourse).Grade = 64m;       // valid percentage
        export.CourseGoals.Single(g => g.CourseId == germanScaled).Grade = 64m;        // 0-100 on a German-scaled course
        export.CourseGoals.Single(g => g.CourseId == germanCourse).Grade = 1.7m;       // valid German grade
        export.CourseGoals.Single(g => g.CourseId == germanCourse2).Grade = 85m;       // no German grade

        var counts = await ImportAsync(export);

        Assert.Equal(2, counts.Dropped["courseGoalGrades"]);
        Assert.DoesNotContain("courseGoals", counts.Dropped.Keys);
        Assert.Equal(export.CourseGoals.Count, counts.Imported["courseGoals"]);
        var goals = (await _client.GetFromJsonAsync<List<CourseGoalDto>>("/api/coursegoals"))!;
        var programmes = (await _client.GetFromJsonAsync<List<StudyProgramSummaryDto>>("/api/studyprograms"))!;
        async Task<CourseGoalDto> GoalOfAsync(string programme, string course)
        {
            var structure = await GetStructureAsync(programmes.Single(p => p.Name == programme).Id);
            return goals.Single(g => g.CourseId == structure.Courses.Single(c => c.Name == course).Id);
        }
        Assert.Equal(64m, (await GoalOfAsync(uk.Name, "Alpha")).Grade);
        Assert.Null((await GoalOfAsync(uk.Name, "Beta")).Grade);
        Assert.Equal(1.7m, (await GoalOfAsync(german.Name, "Alpha")).Grade);
        Assert.Null((await GoalOfAsync(german.Name, "Beta")).Grade);
        Assert.Equal("kept", (await GoalOfAsync(uk.Name, "Beta")).CompletionNote);
        Assert.Equal("kept", (await GoalOfAsync(german.Name, "Beta")).CompletionNote);
    }

    [Fact]
    public async Task AScoreIsCheckedAgainstTheCoursesOwnScale_NotJustTheProgrammes()
    {
        var s = await CreateProgrammeAsync(null);
        var beta = s.Courses.Single(c => c.Name == "Beta").Id;
        var edit = new UpdateStudyProgramRequestDto
        {
            Name = s.Name,
            Version = s.Version,
            Groups = new(),
            Courses = s.Courses.Select(c => new UpdateStudyProgramCourseDto
            {
                Id = c.Id,
                Semester = c.Semester,
                Name = c.Name,
                Code = c.Code,
                Color = c.Color,
                Icon = c.Icon,
                Ects = c.Ects,
                Topics = new(),
                ScaleOverride = c.Name == "Beta" ? new CourseScaleOverride(GradeScale.Percentage, 40m) : null,
            }).ToList(),
        };
        (await _client.PutAsJsonAsync($"/api/studyprograms/{s.Id}", edit)).EnsureSuccessStatusCode();
        await AddAssessmentAsync(beta, "Percent", 1m, 85m);

        var export = await ExportAsync();
        var counts = await ImportAsync(export);

        Assert.Equal(export.Assessments.Count, counts.Imported["assessments"]);
        Assert.DoesNotContain("assessments", counts.Dropped.Keys);
    }
}
