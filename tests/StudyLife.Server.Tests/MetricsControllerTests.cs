// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using StudyLife.Server.Data;
using StudyLife.Shared;

namespace StudyLife.Server.Tests;

/// <summary>
/// Endpoint-level lock for GET /api/metrics/summary (docs/api/metrics-contract-v1) against
/// docs/api/metrics-fixtures.json - the cross-repo pin with studylife-hacs (its own golden test
/// feeds this same file's scenarios through the coordinator's PARSING/mapping instead of
/// recomputing, so a wire-format regression here is exactly the kind of drift that test is meant
/// to catch on the other side). Unlike MetricsGoldenFixtureTests.cs (StudyLife.Shared.Tests,
/// calls StudyMetrics functions directly), this exercises the REAL HTTP endpoint: DB seeded via
/// the normal write endpoints (POST /api/sessions, PUT /api/settings, POST /api/studyprograms),
/// then GET /api/metrics/summary?now=... asserted against the same fixture numbers. Each test
/// uses its own factory/DB (UserSettingsEntity is a per-user singleton row - sharing one DB
/// across scenarios with different weekly goals/selected courses would corrupt each other).
/// </summary>
public class MetricsControllerTests
{
    [Fact]
    public async Task EmptyState_SeededProgramme_MatchesFixtureExpected()
    {
        // "empty_state" scenario: no sessions, no courses selected/completed, default settings
        // (25-30h/week, 100-130h/month) - every metric's zero/empty-input baseline.
        using var factory = new CustomWebApplicationFactory();
        var client = factory.CreateClient();

        var response = await client.GetAsync("/api/metrics/summary?now=2026-01-10T12:00:00");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var dto = await response.Content.ReadFromJsonAsync<MetricsSummaryDto>();
        Assert.NotNull(dto);

        // The seeded user's active programme is their copy of the former built-in programme.
        Assert.False(dto!.Program.IsBuiltIn);
        Assert.Equal(SeededProgramme.ProgramId, dto.Program.Id);
        Assert.Equal(0, dto.Streak.Current);
        Assert.Equal(0, dto.Streak.Longest);
        Assert.Equal(0.0, dto.Hours.Week);
        Assert.Equal(0.0, dto.Hours.Month);
        Assert.Equal(0.0, dto.WeekQuota.Percent);
        Assert.True(dto.WeekQuota.Warning);
        Assert.Equal(25.0, dto.WeekQuota.MissingHours);
        Assert.Equal(0.0, dto.MonthQuota.Percent);
        Assert.True(dto.MonthQuota.Warning);
        Assert.Equal(100.0, dto.MonthQuota.MissingHours);
        Assert.Null(dto.AverageGrade);
        // NOT compared against the fixture's "empty_state" forecast (unavailable there): that
        // scenario's `courses` list is itself empty, whereas this test uses the seeded copy of the
        // former built-in catalog (180 ECTS, 6 semesters) with just no course marked completed yet - a forecast
        // IS available for that combination (CalcForecast only reports unavailable when there's
        // no remaining ECTS or no semester structure, neither of which applies here).
        Assert.True(dto.Forecast.Available);
    }

    [Fact]
    public async Task BuiltinCatalogEctsQuota_MatchesFixtureExpectedAndNewMetrics()
    {
        // "builtin_catalog_ects_quota" scenario on the seeded copy of the former built-in programme
        // (explicitly by id) - its `courses` in the fixture ARE that degree's catalog (the
        // Applied AI template), with the copy's course ids in place of the former ones. selectedCourseIds adds courses 6/7 (not completed) on top of the
        // completed ones, to also exercise topics/neglectedCourse (see the fixture's own
        // "$description" on this scenario's "newMetrics" block).
        using var factory = new CustomWebApplicationFactory();
        var client = factory.CreateClient();

        var settingsResponse = await client.GetAsync("/api/settings");
        var settings = await settingsResponse.Content.ReadFromJsonAsync<UserSettingsDto>();
        Assert.NotNull(settings);
        settings!.SelectedCourseIds = new[] { 1, 2, 3, 4, 5, 24, 25, 6, 7 }.Select(SeededProgramme.Id).ToList();
        settings.CompletedCourseIds = new[] { 1, 2, 3, 4, 5, 24, 25 }.Select(SeededProgramme.Id).ToList();
        var putResponse = await client.PutAsJsonAsync("/api/settings", settings);
        Assert.Equal(HttpStatusCode.OK, putResponse.StatusCode);

        var response = await client.GetAsync($"/api/metrics/summary?program={SeededProgramme.ProgramId}&now=2026-01-10T12:00:00");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var dto = await response.Content.ReadFromJsonAsync<MetricsSummaryDto>();
        Assert.NotNull(dto);

        Assert.Equal(30, dto!.Ects.Earned);
        Assert.Equal(180, dto.Ects.Total);
        Assert.True(dto.Forecast.Available);
        Assert.Equal(new DateTime(2028, 7, 8), dto.Forecast.Date);
        Assert.Equal(0.0, dto.Forecast.RecentWeeklyHours);
        Assert.Null(dto.AverageGrade);
        Assert.Equal(0, dto.Streak.Current);

        // newMetrics block
        Assert.Empty(dto.CourseHours);
        Assert.Equal(0, dto.Topics.Completed);
        Assert.Equal(45, dto.Topics.Total);
        Assert.NotNull(dto.NeglectedCourse);
        Assert.Equal(SeededProgramme.Id(6), dto.NeglectedCourse!.CourseId);
        Assert.Equal("Mathematik: Lineare Algebra", dto.NeglectedCourse.CourseName);
        Assert.Null(dto.NeglectedCourse.LastStudied);
        Assert.Empty(dto.UpcomingCourseGoals);
        Assert.Equal(0.0, dto.MonthComparison.CurrentMonthHours);
        Assert.Equal(0.0, dto.MonthComparison.PreviousMonthHours);
        Assert.False(dto.MonthComparison.HasYearData);
        Assert.Equal("2026-W01", dto.WeeklyReport.WeekId);
        Assert.Equal(0.0, dto.WeeklyReport.Hours);
        Assert.Null(dto.WeeklyReport.TopCourseName);
        Assert.Equal(0, dto.WeeklyReport.SessionCount);

        // todayAndSemester block
        Assert.Equal(0.0, dto.Hours.Today);
        Assert.NotNull(dto.CurrentSemester);
        Assert.Equal(2, dto.CurrentSemester!.Number);
        Assert.Equal(2, dto.CurrentSemester.CourseCount);
        Assert.Equal(new[] { 6, 7 }.Select(SeededProgramme.Id), dto.CurrentSemester.Courses.Select(c => c.CourseId));
        Assert.Equal("Mathematik: Lineare Algebra", dto.CurrentSemester.Courses[0].CourseName);
    }

    [Fact]
    public async Task ForecastNormalPace_CustomProgram_MatchesFixtureExpectedAndNewMetrics()
    {
        // "forecast_normal_pace" scenario: a 2-course custom study program (90 ECTS each,
        // semesters 2/4, no elective groups), one 220h session on course 1 (isCompleted=true),
        // course 1 completed. Custom-course ids are shifted (StudyProgramCatalog.
        // CustomCourseIdOffset) - fetched back via GET /api/courses instead of hardcoded, so this
        // test doesn't depend on the exact assigned id.
        using var factory = new CustomWebApplicationFactory();
        var client = factory.CreateClient();

        var createResponse = await client.PostAsJsonAsync("/api/studyprograms", new CreateStudyProgramRequestDto
        {
            Name = "Forecast Normal Pace",
            Courses = new List<CreateStudyProgramCourseDto>
            {
                new() { Semester = 2, Name = "C1", Ects = 90 },
                new() { Semester = 4, Name = "C2", Ects = 90 },
            },
        });
        Assert.Equal(HttpStatusCode.OK, createResponse.StatusCode);
        var program = await createResponse.Content.ReadFromJsonAsync<StudyProgramSummaryDto>();
        Assert.NotNull(program?.Id);

        var coursesResponse = await client.GetAsync($"/api/courses?program={program!.Id}");
        var courses = await coursesResponse.Content.ReadFromJsonAsync<List<CourseDto>>();
        Assert.NotNull(courses);
        var c1 = courses!.Single(c => c.Name == "C1");
        var c2 = courses.Single(c => c.Name == "C2");

        var settingsResponse = await client.GetAsync("/api/settings");
        var settings = await settingsResponse.Content.ReadFromJsonAsync<UserSettingsDto>();
        Assert.NotNull(settings);
        settings!.ActiveStudyProgramId = program.Id;
        settings.SelectedCourseIds = new List<int> { c1.Id, c2.Id };
        settings.CompletedCourseIds = new List<int> { c1.Id };
        var putResponse = await client.PutAsJsonAsync("/api/settings", settings);
        Assert.Equal(HttpStatusCode.OK, putResponse.StatusCode);

        // The fixture's single 220h session (2026-02-19T00:00..2026-02-28T04:00) can't be created
        // through the real endpoint as one row - SessionService.Validate caps a single session at
        // 24h - nor as 10 real-time rows through it either, now that the server also rejects
        // overlapping sessions for the same user (10x 22h on the same start date all fully
        // overlap, and 220h of non-overlapping time doesn't fit in a single week regardless of
        // how it's sliced). Inserted directly via EF instead, bypassing SessionService's write-path
        // validation entirely (same pattern as SessionsControllerTests.
        // CreateOrphanSessionDirectlyAsync) - AuthUserId is auto-stamped on save
        // (StudyLifeDb.StampAuthUserIdOnAddedEntries). Same total hours (220), same calendar day
        // (still within February, still within the last-completed week 2026-02-16..02-23), same
        // forecast pace (recentWeeklyHours only depends on the total, not the session count) -
        // only SessionCount differs (10, not 1). This is testing metrics AGGREGATION against the
        // shared cross-repo fixture numbers, not session-write validation, so bypassing that
        // validation here is correct rather than a workaround to avoid.
        await factory.WithDbAsync(async db =>
        {
            for (var i = 0; i < 10; i++)
            {
                db.Sessions.Add(new StudySessionEntity
                {
                    CourseId = c1.Id,
                    CourseName = "C1",
                    CourseColor = "#111111",
                    StartTime = new DateTime(2026, 2, 19, 0, 0, 0),
                    EndTime = new DateTime(2026, 2, 19, 22, 0, 0),
                    IsCompleted = true,
                    TimerModeId = 1,
                });
            }
            await db.SaveChangesAsync();
        });

        var response = await client.GetAsync("/api/metrics/summary?now=2026-03-01T12:00:00");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var dto = await response.Content.ReadFromJsonAsync<MetricsSummaryDto>();
        Assert.NotNull(dto);

        Assert.False(dto!.Program.IsBuiltIn);
        Assert.Equal(program.Id, dto.Program.Id);
        Assert.Equal(0, dto.Streak.Current);
        Assert.Equal(1, dto.Streak.Longest);
        Assert.Equal(90, dto.Ects.Earned);
        Assert.Equal(180, dto.Ects.Total);
        Assert.True(dto.Forecast.Available);
        Assert.Equal(new DateTime(2027, 2, 28), dto.Forecast.Date);
        Assert.Equal(27.5, dto.Forecast.RecentWeeklyHours, precision: 6);

        // newMetrics block
        var courseHours = Assert.Single(dto.CourseHours);
        Assert.Equal(c1.Id, courseHours.CourseId);
        Assert.Equal("C1", courseHours.CourseName);
        Assert.Equal("#6C5CE7", courseHours.CourseColor); // catalog default (CreateStudyProgramCourseDto.Color not set) - CourseHours reports the CATALOG course's color, not the session's own CourseColor field
        Assert.Equal(220.0, courseHours.Hours, precision: 6);
        Assert.Equal(10, courseHours.SessionCount);

        Assert.Equal(0, dto.Topics.Completed);
        Assert.Equal(0, dto.Topics.Total);
        Assert.Null(dto.NeglectedCourse); // only 1 active (non-completed) selected course - below the 2+-courses gate
        Assert.Empty(dto.UpcomingCourseGoals);

        // Like-for-like: 'now' is March 1st, so only February 1st is compared - the sessions on
        // Feb 19 lie outside that day range (the full-month comparison used to read -220h).
        Assert.Equal(0.0, dto.MonthComparison.CurrentMonthHours);
        Assert.Equal(0.0, dto.MonthComparison.PreviousMonthHours, precision: 6);
        Assert.Equal(0.0, dto.MonthComparison.DeltaVsPreviousMonth, precision: 6);
        Assert.False(dto.MonthComparison.HasYearData);

        Assert.Equal("2026-W08", dto.WeeklyReport.WeekId);
        Assert.Equal(220.0, dto.WeeklyReport.Hours, precision: 6);
        Assert.Equal(220.0, dto.WeeklyReport.DeltaVsPreviousWeek, precision: 6);
        Assert.Equal("C1", dto.WeeklyReport.TopCourseName);
        Assert.Equal(10, dto.WeeklyReport.SessionCount);

        // todayAndSemester block
        Assert.Equal(0.0, dto.Hours.Today);
        Assert.NotNull(dto.CurrentSemester);
        Assert.Equal(4, dto.CurrentSemester!.Number);
        Assert.Equal(1, dto.CurrentSemester.CourseCount);
        var semesterCourse = Assert.Single(dto.CurrentSemester.Courses);
        Assert.Equal(c2.Id, semesterCourse.CourseId);
        Assert.Equal("C2", semesterCourse.CourseName);
    }

    [Fact]
    public async Task HoursTodayAndCurrentSemester_MatchFixture_AndIgnoreOtherProgrammes()
    {
        // "hours_today_and_current_semester" scenario, endpoint-level, as a custom programme.
        // On top of the fixture: a second programme whose course is selected too and has a
        // studied session today - neither may leak into this programme's numbers.
        using var factory = new CustomWebApplicationFactory();
        var client = factory.CreateClient();

        var create = await client.PostAsJsonAsync("/api/studyprograms", new CreateStudyProgramRequestDto
        {
            Name = "Today And Semester",
            Courses = new List<CreateStudyProgramCourseDto>
            {
                new() { Semester = 2, Name = "C1", Ects = 6 },
                new() { Semester = 3, Name = "C2", Ects = 6 },
                new() { Semester = 3, Name = "C3", Ects = 6 },
                new() { Semester = 3, Name = "C4", Ects = 8 },
                new() { Semester = 4, Name = "C5", Ects = 6 },
            },
        });
        Assert.Equal(HttpStatusCode.OK, create.StatusCode);
        var program = await create.Content.ReadFromJsonAsync<StudyProgramSummaryDto>();
        var createOther = await client.PostAsJsonAsync("/api/studyprograms", new CreateStudyProgramRequestDto
        {
            Name = "Other",
            Courses = new List<CreateStudyProgramCourseDto>
            {
                new() { Semester = 6, Name = "O1", Ects = 5 },
                new() { Semester = 6, Name = "O2", Ects = 5 },
                new() { Semester = 6, Name = "O3", Ects = 5 },
            },
        });
        var other = await createOther.Content.ReadFromJsonAsync<StudyProgramSummaryDto>();

        var courses = (await (await client.GetAsync($"/api/courses?program={program!.Id}")).Content.ReadFromJsonAsync<List<CourseDto>>())!;
        var otherCourses = (await (await client.GetAsync($"/api/courses?program={other!.Id}")).Content.ReadFromJsonAsync<List<CourseDto>>())!;
        int Id(string name) => courses.Single(c => c.Name == name).Id;

        var settings = (await (await client.GetAsync("/api/settings")).Content.ReadFromJsonAsync<UserSettingsDto>())!;
        settings.ActiveStudyProgramId = program.Id;
        settings.SelectedCourseIds = courses.Select(c => c.Id).Concat(otherCourses.Select(c => c.Id)).ToList();
        settings.CompletedCourseIds = new List<int> { Id("C4") };
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync("/api/settings", settings)).StatusCode);

        async Task AddAsync(int courseId, DateTime start, DateTime end, bool completed) =>
            Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/sessions", new StudySessionDto
            {
                CourseId = courseId,
                CourseName = "x",
                CourseColor = "#111111",
                StartTime = start,
                EndTime = end,
                IsCompleted = completed,
            })).StatusCode);
        var day = new DateTime(2026, 3, 4);
        await AddAsync(Id("C1"), day.AddDays(-1).AddHours(18), day.AddDays(-1).AddHours(20), true);
        await AddAsync(Id("C2"), day.AddHours(9), day.AddHours(10.5), true);
        await AddAsync(Id("C3"), day.AddHours(12), day.AddHours(13), false);
        await AddAsync(Id("C2"), day.AddHours(14.5), day.AddHours(16), false);
        await AddAsync(Id("C3"), day.AddHours(19), day.AddHours(20), false);
        await AddAsync(otherCourses[0].Id, day.AddHours(7), day.AddHours(8), true); // other programme

        var response = await client.GetAsync("/api/metrics/summary?now=2026-03-04T15:00:00");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var dto = (await response.Content.ReadFromJsonAsync<MetricsSummaryDto>())!;

        Assert.Equal(2.5, dto.Hours.Today, precision: 6);
        Assert.Equal(4.5, dto.Hours.Week, precision: 6);
        Assert.NotNull(dto.CurrentSemester);
        Assert.Equal(3, dto.CurrentSemester!.Number);
        Assert.Equal(2, dto.CurrentSemester.CourseCount);
        Assert.Equal(new[] { Id("C2"), Id("C3") }, dto.CurrentSemester.Courses.Select(c => c.CourseId));
        Assert.Equal(new[] { "C2", "C3" }, dto.CurrentSemester.Courses.Select(c => c.CourseName));

        // The other programme, asked for explicitly, gets its own semester and today figure.
        var otherDto = (await (await client.GetAsync($"/api/metrics/summary?program={other.Id}&now=2026-03-04T15:00:00"))
            .Content.ReadFromJsonAsync<MetricsSummaryDto>())!;
        Assert.Equal(1.0, otherDto.Hours.Today, precision: 6);
        Assert.Equal(6, otherDto.CurrentSemester!.Number);
        Assert.Equal(3, otherDto.CurrentSemester.CourseCount);
    }

    [Fact]
    public async Task CurrentSemester_IsNullWithoutAnActiveCourse_AndSerializedAsNull()
    {
        using var factory = new CustomWebApplicationFactory();
        var client = factory.CreateClient();
        var settings = (await (await client.GetAsync("/api/settings")).Content.ReadFromJsonAsync<UserSettingsDto>())!;
        // An empty selection is stored as "" and read back as the default selection
        // (SettingsService.ToDto), so "no active course" is reached by completing everything
        // that is selected.
        settings.SelectedCourseIds = new[] { 1, 2, 3, 4 }.Select(SeededProgramme.Id).ToList();
        settings.CompletedCourseIds = new[] { 1, 2, 3, 4 }.Select(SeededProgramme.Id).ToList();
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync("/api/settings", settings)).StatusCode);

        var json = await client.GetStringAsync("/api/metrics/summary?now=2026-01-10T12:00:00");

        using var doc = System.Text.Json.JsonDocument.Parse(json);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, doc.RootElement.GetProperty("currentSemester").ValueKind);
        Assert.Equal(0.0, doc.RootElement.GetProperty("hours").GetProperty("today").GetDouble());
    }

    [Fact]
    public async Task WeekAndMonthHours_AndQuota_AreStudiedOnly_PlannedIsReportedSeparately()
    {
        // "week_start_monday_and_studied_semantics" scenario, endpoint-level: a completed
        // session and one still scheduled for later today, both in the current week/month.
        // Hours.Week/Month AND WeekQuota/MonthQuota.Hours count only the completed one
        // (StudyMetrics.IsStudied); the scheduled hour is PlannedHours, and MissingHours is the
        // distance to the minimum - see docs/ARCHITECTURE.md "Number semantics".
        using var factory = new CustomWebApplicationFactory();
        var client = factory.CreateClient();

        var studied = await client.PostAsJsonAsync("/api/sessions", new StudySessionDto
        {
            CourseId = SeededProgramme.Id(1),
            CourseName = "Artificial Intelligence",
            CourseColor = "#111111",
            StartTime = new DateTime(2026, 1, 5, 9, 0, 0),
            EndTime = new DateTime(2026, 1, 5, 11, 0, 0),
            IsCompleted = true,
        });
        Assert.Equal(HttpStatusCode.OK, studied.StatusCode);

        var plannedLater = await client.PostAsJsonAsync("/api/sessions", new StudySessionDto
        {
            CourseId = SeededProgramme.Id(1),
            CourseName = "Artificial Intelligence",
            CourseColor = "#111111",
            StartTime = new DateTime(2026, 1, 8, 20, 0, 0),
            EndTime = new DateTime(2026, 1, 8, 21, 0, 0),
            IsCompleted = false,
        });
        Assert.Equal(HttpStatusCode.OK, plannedLater.StatusCode);

        var response = await client.GetAsync("/api/metrics/summary?now=2026-01-08T18:00:00");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var dto = await response.Content.ReadFromJsonAsync<MetricsSummaryDto>();
        Assert.NotNull(dto);

        Assert.Equal(2.0, dto!.Hours.Week, precision: 6); // only the 09-11 studied session
        Assert.Equal(dto.Hours.Week, dto.WeekQuota.Hours, precision: 6); // same number on every card
        Assert.Equal(1.0, dto.WeekQuota.PlannedHours, precision: 6); // the 20-21 session, not counted
        Assert.Equal(dto.WeekQuota.TargetMin - 2.0, dto.WeekQuota.MissingHours, precision: 6); // to the MINIMUM
        Assert.Equal(2.0, dto.Hours.Month, precision: 6);
        Assert.Equal(dto.Hours.Month, dto.MonthQuota.Hours, precision: 6);
        Assert.Equal(1.0, dto.MonthQuota.PlannedHours, precision: 6);
        Assert.Equal(dto.MonthQuota.TargetMin - 2.0, dto.MonthQuota.MissingHours, precision: 6);
    }

    [Fact]
    public async Task PastNow_CoversExactlyThatMonthAndWeek_NotTheSessionsAfterIt()
    {
        // The voice bridge asks now=<last second of the previous month> for "last month in full".
        // A timer-completed session on 1 December (and a planned one later in December) must not
        // leak into November's numbers.
        using var factory = new CustomWebApplicationFactory();
        var client = factory.CreateClient();

        async Task AddAsync(DateTime start, double hours, bool completed) =>
            Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/sessions", new StudySessionDto
            {
                CourseId = SeededProgramme.Id(1),
                CourseName = "Artificial Intelligence",
                CourseColor = "#111111",
                StartTime = start,
                EndTime = start.AddHours(hours),
                IsCompleted = completed,
            })).StatusCode);
        await AddAsync(new DateTime(2026, 11, 2, 9, 0, 0), 2, true);   // Monday of an earlier week
        await AddAsync(new DateTime(2026, 11, 30, 9, 0, 0), 3, true);  // Monday 30 Nov: today, week and month
        await AddAsync(new DateTime(2026, 12, 1, 9, 0, 0), 4, true);   // Tuesday 1 Dec: same ISO week, next month
        await AddAsync(new DateTime(2026, 12, 20, 9, 0, 0), 1, false); // planned, next month

        var dto = (await (await client.GetAsync("/api/metrics/summary?now=2026-11-30T23:59:59"))
            .Content.ReadFromJsonAsync<MetricsSummaryDto>())!;

        Assert.Equal(5.0, dto.Hours.Month, precision: 6);
        Assert.Equal(5.0, dto.MonthQuota.Hours, precision: 6);
        Assert.Equal(0.0, dto.MonthQuota.PlannedHours, precision: 6);
        Assert.Equal(3.0, dto.Hours.Today, precision: 6);
        // The week of 30 Nov runs to Sunday 6 Dec: the calendar week, not cut at the month end.
        // The 1 Dec session is timer-completed, so it is studied time of that week.
        Assert.Equal(7.0, dto.Hours.Week, precision: 6);
    }

    [Fact]
    public async Task NonExistentProgram_Returns404()
    {
        using var factory = new CustomWebApplicationFactory();
        var client = factory.CreateClient();

        var response = await client.GetAsync("/api/metrics/summary?program=987654");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Achievements_ReturnsAll44TiersInCatalogOrder()
    {
        using var factory = new CustomWebApplicationFactory();
        var client = factory.CreateClient();

        var response = await client.GetAsync("/api/metrics/achievements");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var dto = await response.Content.ReadFromJsonAsync<MetricsAchievementsDto>();
        Assert.NotNull(dto);
        Assert.Equal(44, dto!.Tiers.Count);
        Assert.Equal(0, dto.Unlocked); // fresh DB, nothing studied yet
        Assert.Equal(44, dto.Total);
        Assert.Equal(AchievementCatalog.HoursKey, dto.Tiers[0].Category);
        Assert.Equal(AchievementCatalog.ProgramsKey, dto.Tiers[^1].Category);
    }
}
