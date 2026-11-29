// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using Microsoft.EntityFrameworkCore;
using StudyLife.Server.Services;
using StudyLife.Server.Services.SampleData;
using StudyLife.Shared;

namespace StudyLife.Server.Tests;

/// <summary>
/// What the App Store screenshots of the demo show (Demo:Clock 09:41, both demo languages),
/// computed by the same shared builders the dashboard and stats pages use:
/// the week and month quota tiles are on track (no "below target" badge), the semester comparison
/// has a previous semester with hours, a grade and ECTS, and the German and English datasets
/// show the same numbers.
/// </summary>
public class DemoStoreNumbersTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory;

    public DemoStoreNumbersTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
        _factory.CreateClient();
    }

    /// <summary>Reseeds the demo for <paramref name="now"/> and assembles the builder inputs from
    /// the database the way the summary endpoints do (the demo has exactly one settings row).</summary>
    private async Task<SeededSummaryInputs.Inputs> SeedAsync(DateTime now, SampleDataLanguage language)
    {
        await _factory.WithDbAsync(db => DemoSeeder.ReseedAsync(db, now, language));
        return await _factory.WithDbAsync(async db =>
        {
            var demoUserId = await db.Settings.IgnoreQueryFilters().AsNoTracking().Select(s => s.AuthUserId).SingleAsync();
            return await SeededSummaryInputs.LoadAsync(db, demoUserId, now);
        });
    }

    public static TheoryData<string, SampleDataLanguage> Days()
    {
        // Three weeks across a month boundary (the hardest days: a Monday morning, the 1st of a
        // month) plus the day the v3.39.12 screenshots were taken.
        var data = new TheoryData<string, SampleDataLanguage>();
        var days = Enumerable.Range(0, 21).Select(i => new DateTime(2026, 11, 23).AddDays(i)).Append(new DateTime(2026, 11, 20));
        foreach (var day in days)
            foreach (var language in new[] { SampleDataLanguage.German, SampleDataLanguage.English })
                data.Add(day.ToString("yyyy-MM-dd"), language);
        return data;
    }

    [Theory]
    [MemberData(nameof(Days))]
    public async Task The_demo_quotas_and_graduation_goal_are_on_track_at_the_screenshot_clock(string day, SampleDataLanguage language)
    {
        await AssertOnTrackAsync(DateTime.Parse(day).Add(new TimeSpan(9, 41, 0)), language);
    }

    [Theory]
    [InlineData("2026-11-30")] // a Monday: the week has just one finished session
    [InlineData("2026-12-01")] // the 1st of a month
    [InlineData("2026-12-31")] // a month's last day, late in the evening
    public async Task The_demo_quotas_are_on_track_at_any_clock_time(string day)
    {
        var date = DateTime.Parse(day);
        await AssertOnTrackAsync(date.Add(new TimeSpan(8, 31, 0)), SampleDataLanguage.German); // right after the morning session
        await AssertOnTrackAsync(date.Add(new TimeSpan(23, 20, 0)), SampleDataLanguage.English);
    }

    private async Task AssertOnTrackAsync(DateTime now, SampleDataLanguage language)
    {
        var seeded = await SeedAsync(now, language);

        var summary = DashboardSummaryBuilder.Build(seeded.Dashboard);
        var sessions = summary.Sessions;
        var graduation = summary.Progress.GraduationGoal;
        Assert.True(graduation.Visible && !graduation.Expired && graduation.OnTrack,
            $"graduation goal behind pace at {now:u} ({language}): needs {graduation.RequiredValue} h/week, pace {graduation.PaceValue}");

        // Progress is studied time only (planned sessions never count): the seeded minimums are
        // capped at what is studied so far, so a fresh demo never reads "below target".
        Assert.False(sessions.WeekQuota.Warning, $"week below target at {now:u} ({language}): {sessions.WeekQuota.HoursLabel} of {sessions.WeekQuota.TargetMin}-{sessions.WeekQuota.TargetMax} h");
        Assert.False(sessions.MonthQuota.Warning, $"month below target at {now:u} ({language}): {sessions.MonthQuota.HoursLabel} of {sessions.MonthQuota.TargetMin}-{sessions.MonthQuota.TargetMax} h");
        Assert.Equal("", sessions.WeekQuota.MissingLabel);
        Assert.Equal("", sessions.MonthQuota.MissingLabel);
        Assert.InRange(sessions.WeekQuota.TargetMin, 1, SampleStudyGoals.SamplePace.WeeklyMinHours);
        Assert.InRange(sessions.MonthQuota.TargetMin, 1, SampleStudyGoals.SamplePace.MonthlyMinHours);
        Assert.Equal(SampleStudyGoals.SamplePace.WeeklyMaxHours, sessions.WeekQuota.TargetMax);
        Assert.Equal(SampleStudyGoals.SamplePace.MonthlyMaxHours, sessions.MonthQuota.TargetMax);
    }

    [Fact]
    public async Task Before_the_first_session_of_a_monday_the_goal_is_the_smallest_one_and_the_tile_stays_consistent()
    {
        // Nothing can be studied yet at 00:05 on a Monday, and a goal below one hour does not
        // exist: this is the one moment a fresh demo may read below target. It must still be the
        // smallest possible goal, with warning and "still need" agreeing, and the graduation card
        // must not be behind.
        var seeded = await SeedAsync(new DateTime(2026, 11, 30, 0, 5, 0), SampleDataLanguage.German);
        var summary = DashboardSummaryBuilder.Build(seeded.Dashboard);
        var week = summary.Sessions.WeekQuota;

        Assert.Equal(1, week.TargetMin);
        Assert.Equal(week.Warning, week.MissingLabel != "");
        Assert.True(summary.Progress.GraduationGoal.OnTrack);
    }
    [Fact]
    public async Task The_goal_plan_only_adds_future_evening_sessions_on_free_days()
    {
        var now = new DateTime(2026, 11, 30, 9, 41, 0); // a Monday: the plan has work to do
        await SeedAsync(now, SampleDataLanguage.German);
        var planned = await _factory.WithDbAsync(db => db.Sessions.IgnoreQueryFilters().AsNoTracking()
            .Where(s => !s.IsCompleted).ToListAsync());

        Assert.True(planned.Count > 5, "the goal plan adds sessions beyond the fixed five");
        Assert.All(planned, s => Assert.True(s.StartTime > now));
        // One planned session per day at most: the plan only uses days without any session.
        Assert.Equal(planned.Count, planned.Select(s => s.StartTime.Date).Distinct().Count());
        Assert.All(planned.Where(s => s.StartTime.TimeOfDay == SampleDataset.GoalPlanStart),
            s => Assert.Equal(SampleDataset.PlannedLength, s.EndTime - s.StartTime));
    }

    [Theory]
    [InlineData(SampleDataLanguage.German)]
    [InlineData(SampleDataLanguage.English)]
    public async Task The_semester_comparison_has_a_previous_semester_with_hours_grade_and_ects(SampleDataLanguage language)
    {
        var seeded = await SeedAsync(new DateTime(2026, 11, 20, 9, 41, 0), language);

        var comparison = StatsSummaryBuilder.Build(seeded.Stats).Extended.SemesterComparison;

        Assert.True(comparison.HasData);
        Assert.Equal(2, comparison.CurrentSemester);
        Assert.True(comparison.PreviousHours > 50, $"previous semester only {comparison.PreviousHours}h");
        Assert.NotNull(comparison.PreviousGrade);
        Assert.Equal(25, comparison.PreviousEcts);
        Assert.True(comparison.CurrentHours > 0);
    }

    [Fact]
    public async Task The_german_and_english_demo_show_the_same_numbers()
    {
        var now = new DateTime(2026, 11, 20, 9, 41, 0);
        var german = await SeedAsync(now, SampleDataLanguage.German);
        var english = await SeedAsync(now, SampleDataLanguage.English);

        var de = DashboardSummaryBuilder.Build(german.Dashboard);
        var en = DashboardSummaryBuilder.Build(english.Dashboard);
        Assert.Equal(25, de.Goals.EctsEarned);
        Assert.Equal(180, de.Goals.EctsTotal);
        Assert.Equal(de.Goals.EctsEarned, en.Goals.EctsEarned);
        Assert.Equal(de.Goals.EctsTotal, en.Goals.EctsTotal);
        Assert.Equal(de.Goals.AverageGradeLabel, en.Goals.AverageGradeLabel);
        Assert.Equal(de.Progress.Forecast.DateLabel, en.Progress.Forecast.DateLabel);
        Assert.Equal(de.Sessions.WeekQuota.HoursLabel, en.Sessions.WeekQuota.HoursLabel);
        Assert.Equal(de.Sessions.MonthQuota.HoursLabel, en.Sessions.MonthQuota.HoursLabel);

        var deStats = StatsSummaryBuilder.Build(german.Stats);
        var enStats = StatsSummaryBuilder.Build(english.Stats);
        Assert.Equal(deStats.Core.TotalHoursLabel, enStats.Core.TotalHoursLabel);
        Assert.Equal(deStats.Core.Forecast.DateLabel, enStats.Core.Forecast.DateLabel);
        Assert.Equal(deStats.Extended.SemesterComparison.PreviousHours, enStats.Extended.SemesterComparison.PreviousHours);
        Assert.Equal(deStats.Extended.SemesterComparison.PreviousEcts, enStats.Extended.SemesterComparison.PreviousEcts);
    }
}
