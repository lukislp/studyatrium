// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Net;
using System.Net.Http.Json;
using StudyLife.Shared;
using StudyLife.Shared.Grading;

namespace StudyLife.Server.Tests;

/// <summary>
/// The grade calculation as the endpoints serve it: dashboard, stats, report and the metrics API
/// compute the average and the per-course grades through the grading scheme. One programme with
/// four courses covers the owner decisions: a manual grade wins over assessments, a fully graded
/// course counts, a partially graded one is provisional (shown, not counted), an ungraded one is none.
/// </summary>
public class GradeWiringEndpointTests : IClassFixture<CustomWebApplicationFactory>
{
    private static int _scenarioCount;
    private readonly HttpClient _client;

    public GradeWiringEndpointTests(CustomWebApplicationFactory factory) => _client = factory.CreateClient();

    private sealed record Scenario(int ProgramId, int Manual, int Complete, int Partial, int Empty);

    /// <summary>
    /// A (5 ECTS each, semester 1): manual 2.0 plus an assessment scored 1.0 that must lose,
    /// complete 60 x 3.0 + 40 x 2.0 = 2.6, partial 60 x 1.0 + one open 40, empty. With a percentage
    /// scheme the same results are scored as 100 - (grade - 1) x 20 and the course "manual" has no
    /// entered grade (the stored final grade is a German one), so its assessment decides.
    /// </summary>
    private async Task<Scenario> BuildScenarioAsync(GradingScheme? scheme = null)
    {
        var created = await _client.PostAsJsonAsync("/api/studyprograms", new CreateStudyProgramRequestDto
        {
            Name = $"Wiring {Guid.NewGuid():N}",
            Courses = new()
            {
                new() { Semester = 1, Name = "Manual", Ects = 5 }, new() { Semester = 1, Name = "Complete", Ects = 5 },
                new() { Semester = 1, Name = "Partial", Ects = 5 }, new() { Semester = 1, Name = "Empty", Ects = 5 },
            },
            GradingScheme = scheme,
        });
        created.EnsureSuccessStatusCode();
        var program = (await created.Content.ReadFromJsonAsync<StudyProgramSummaryDto>())!;
        var structure = (await _client.GetFromJsonAsync<StudyProgramStructureDto>($"/api/studyprograms/{program.Id}/structure"))!;
        var ids = structure.Courses.Select(c => c.Id).ToList();
        var s = new Scenario(program.Id, ids[0], ids[1], ids[2], ids[3]);

        // Scores are values of the programme's scale; the German ones are multiplied for a percentage programme.
        decimal Score(decimal german) => scheme is null ? german : GradeScale.Percentage.Max - (german - 1m) * 20m;
        await PostAssessmentAsync(s.Manual, "Exam", 100m, Score(1.0m));
        await PostAssessmentAsync(s.Complete, "Exam", 60m, Score(3.0m));
        await PostAssessmentAsync(s.Complete, "Quiz", 40m, Score(2.0m));
        await PostAssessmentAsync(s.Partial, "Exam", 60m, Score(1.0m));
        await PostAssessmentAsync(s.Partial, "Quiz", 40m, null);

        if (scheme is null)
        {
            // A final grade entered on the course (today's course goal, a German grade).
            var goal = await _client.PutAsJsonAsync($"/api/coursegoals/{s.Manual}",
                new CourseGoalDto { CourseId = s.Manual, CourseName = "Manual", Grade = 2.0m });
            goal.EnsureSuccessStatusCode();
        }

        // Course rows list the courses with studied time, so every course gets one finished session.
        // One day per scenario: the class shares one user, and sessions of that user must not overlap.
        var day = DateTime.Today.AddDays(-1 - Interlocked.Increment(ref _scenarioCount));
        for (var i = 0; i < ids.Count; i++)
        {
            var courseId = ids[i];
            var session = await _client.PostAsJsonAsync("/api/sessions", new StudySessionDto
            {
                CourseId = courseId,
                CourseName = "x",
                CourseColor = "#000000",
                StartTime = day.AddHours(9 + 2 * i),
                EndTime = day.AddHours(10 + 2 * i),
                IsCompleted = true,
            });
            Assert.True(session.IsSuccessStatusCode, await session.Content.ReadAsStringAsync());
        }

        await BackgroundTaskTestSettings.PutAsync(_client, settings =>
        {
            settings.ActiveStudyProgramId = program.Id;
            settings.SelectedCourseIds = ids;
        });
        return s;
    }

    private async Task PostAssessmentAsync(int courseId, string name, decimal weight, decimal? score)
    {
        var response = await _client.PostAsJsonAsync($"/api/courses/{courseId}/assessments",
            new AssessmentRequestDto { Name = name, Weight = weight, Score = score });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static string NowQuery() => Uri.EscapeDataString(DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss"));

    private static CourseGradeDto Of(IEnumerable<CourseGradeDto> grades, int courseId) =>
        grades.Single(g => g.CourseId == courseId);

    private static void AssertThreeGrades(IReadOnlyCollection<CourseGradeDto> grades, Scenario s)
    {
        // The ungraded course is not listed at all.
        Assert.Equal(3, grades.Count);

        var manual = Of(grades, s.Manual);
        Assert.Equal(2.0m, manual.EffectiveGrade);
        Assert.Equal("manual", manual.GradeSource);
        Assert.False(manual.IsProvisional);
        Assert.Equal(1m, manual.GradedShare);

        var complete = Of(grades, s.Complete);
        Assert.Equal(2.6m, complete.EffectiveGrade);
        Assert.Equal("assessments", complete.GradeSource);
        Assert.False(complete.IsProvisional);
        Assert.Equal(1m, complete.GradedShare);

        var partial = Of(grades, s.Partial);
        Assert.Equal(1.0m, partial.EffectiveGrade);
        Assert.Equal("assessments", partial.GradeSource);
        Assert.True(partial.IsProvisional);
        Assert.Equal(0.6m, partial.GradedShare);
    }

    [Fact]
    public async Task Metrics_AverageCountsManualAndCompleteCourses_ProvisionalIsShownButNotCounted()
    {
        var s = await BuildScenarioAsync();

        var dto = (await _client.GetFromJsonAsync<MetricsSummaryDto>($"/api/metrics/summary?program={s.ProgramId}"))!;

        // (2.0 + 2.6) / 2: the manual grade wins over its 1.0 assessment, the partial course is left out.
        Assert.Equal(2.3m, dto.AverageGrade);
        Assert.Equal(2.3m, dto.AverageGradeNative);
        Assert.Equal(GradeScaleKind.GermanGrade, dto.GradeScale.Kind);
        AssertThreeGrades(dto.CourseGrades, s);
    }

    [Fact]
    public async Task Dashboard_AverageLabelAndCourseGradesAreCalculatedThroughTheScheme()
    {
        var s = await BuildScenarioAsync();

        var dto = (await _client.GetFromJsonAsync<DashboardSummaryDto>($"/api/dashboard/summary?now={NowQuery()}"))!;

        Assert.Equal("2,30", dto.Goals.AverageGradeLabel);
        Assert.Equal(2.3m, dto.Goals.AverageGradeNative);
        AssertThreeGrades(dto.Goals.CourseGrades, s);
    }

    [Fact]
    public async Task Report_RowsCarryTheEffectiveGradeNextToTheStoredOne()
    {
        var s = await BuildScenarioAsync();

        var dto = (await _client.GetFromJsonAsync<ReportSummaryDto>($"/api/report/summary?now={NowQuery()}"))!;

        Assert.Equal("2,30", dto.AverageGradeLabel);
        Assert.Equal(2.3m, dto.AverageGradeNative);
        var manual = dto.CourseRows.Single(r => r.Course.Id == s.Manual);
        Assert.Equal(2.0m, manual.Grade);
        Assert.Equal("manual", manual.GradeSource);
        var complete = dto.CourseRows.Single(r => r.Course.Id == s.Complete);
        Assert.Null(complete.Grade);
        Assert.Equal(2.6m, complete.EffectiveGrade);
        Assert.False(complete.IsProvisional);
        var partial = dto.CourseRows.Single(r => r.Course.Id == s.Partial);
        Assert.True(partial.IsProvisional);
        Assert.Equal(0.6m, partial.GradedShare);
        var empty = dto.CourseRows.Single(r => r.Course.Id == s.Empty);
        Assert.Equal("none", empty.GradeSource);
        Assert.Null(empty.EffectiveGrade);
    }

    [Fact]
    public async Task Stats_AverageAndRowsAreCalculatedThroughTheScheme()
    {
        var s = await BuildScenarioAsync();

        var dto = (await _client.GetFromJsonAsync<StatsSummaryDto>($"/api/stats/summary?now={NowQuery()}"))!;

        Assert.Equal("2,30", dto.Core.AverageGradeLabel);
        Assert.Equal(2.3m, dto.Core.AverageGradeNative);
        var partial = dto.Core.CourseRows.Single(r => r.Course.Id == s.Partial);
        Assert.True(partial.IsProvisional);
        Assert.Equal(1.0m, partial.EffectiveGrade);
        // The semester bar counts the two courses that are in the average.
        var semester = Assert.Single(dto.Core.GradeHistory);
        Assert.Equal(2.3m, semester.AvgGrade);
        Assert.Equal(2, semester.CourseCount);
    }

    [Fact]
    public async Task PercentageProgramme_KeepsTheGermanFieldAndAddsTheNativeAverage()
    {
        var scheme = GradingPresets.Germany with { Scale = GradeScale.Percentage, PassMark = 40m };
        var s = await BuildScenarioAsync(scheme);

        var dto = (await _client.GetFromJsonAsync<MetricsSummaryDto>($"/api/metrics/summary?program={s.ProgramId}"))!;

        Assert.Equal(GradeScaleKind.Percentage, dto.GradeScale.Kind);
        // manual-course exam 100; complete course 60 x 60 + 40 x 80 = 68; the partial course is provisional.
        Assert.Equal(100m, Of(dto.CourseGrades, s.Manual).EffectiveGrade);
        Assert.Equal(68m, Of(dto.CourseGrades, s.Complete).EffectiveGrade);
        Assert.True(Of(dto.CourseGrades, s.Partial).IsProvisional);
        Assert.Equal(84m, dto.AverageGradeNative);
        // The German field keeps its meaning: the modified Bavarian conversion of the native average.
        Assert.Equal(1m + 3m * (100m - 84m) / (100m - 40m), dto.AverageGrade);
    }

    [Fact]
    public async Task AssessmentWrite_IsVisibleOnTheNextMetricsCall()
    {
        var s = await BuildScenarioAsync();
        var before = (await _client.GetFromJsonAsync<MetricsSummaryDto>($"/api/metrics/summary?program={s.ProgramId}"))!;
        Assert.Equal(2.3m, before.AverageGrade);

        // Grade the open quiz of the partial course: it becomes complete and joins the average.
        var all = (await _client.GetFromJsonAsync<CourseAssessmentsDto>($"/api/courses/{s.Partial}/assessments"))!;
        var quiz = all.Assessments.Single(a => a.Name == "Quiz");
        var update = await _client.PutAsJsonAsync($"/api/courses/{s.Partial}/assessments/{quiz.Id}",
            new AssessmentRequestDto { Name = "Quiz", Weight = 40m, Score = 3.0m });
        update.EnsureSuccessStatusCode();

        var after = (await _client.GetFromJsonAsync<MetricsSummaryDto>($"/api/metrics/summary?program={s.ProgramId}"))!;
        // partial = (60 x 1.0 + 40 x 3.0) / 100 = 1.8; (2.0 + 2.6 + 1.8) / 3 = 2.1333...
        Assert.Equal(6.4m / 3m, after.AverageGrade);
        Assert.False(Of(after.CourseGrades, s.Partial).IsProvisional);
    }

    [Fact]
    public async Task Progress_SharedPageAverageIsTheSameCalculation()
    {
        await BuildScenarioAsync();
        var token = await EnableProgressShareAsync();

        var dto = (await _client.GetFromJsonAsync<ProgressShareDto>($"/api/progress/shared/{token}"))!;

        Assert.Equal(2.3m, dto.AverageGrade);
        Assert.Equal(2.3m, dto.AverageGradeNative);
        Assert.Equal(GradeScaleKind.GermanGrade, dto.GradeScale.Kind);
    }

    private async Task<string> EnableProgressShareAsync()
    {
        var response = await _client.PostAsync("/api/settings/progress-share/enable", null);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<UserSettingsDto>())!.ProgressShareToken!;
    }
}
