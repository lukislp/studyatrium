// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using Bunit;
using Microsoft.Extensions.DependencyInjection;
using StudyLife.Client.Components.Calendar;
using StudyLife.Client.Services;
using StudyLife.Shared;

namespace StudyLife.Client.Tests;

/// <summary>The calendar grid is placed in minutes and measured by the stylesheet (TimeGrid): the minute
/// maths here, the emitted custom properties below.</summary>
public class TimeGridTests
{
    [Fact]
    public void A_day_is_1440_minutes_of_24_hours()
    {
        Assert.Equal(1440, TimeGrid.MinutesPerDay);
        Assert.Equal("--grid-minutes:1440", TimeGrid.GridMinutes);
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(9, 41, 581)]
    [InlineData(23, 59, 1439)]
    public void A_time_falls_on_its_minute_of_the_day(int hour, int minute, int expected)
    {
        Assert.Equal(expected, TimeGrid.MinuteOfDay(new DateTime(2026, 11, 15, hour, minute, 30)));
    }

    [Theory]
    [InlineData(780, 15, "--at:780;--len:15")]
    [InlineData(0, 22.5, "--at:0;--len:22.5")]
    [InlineData(60, 16, "--at:60;--len:16")]
    public void A_span_is_emitted_as_minutes_with_a_dot_decimal(int start, double length, string expected)
    {
        var culture = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
            Assert.Equal(expected, TimeGrid.Span(start, length));
        }
        finally { Thread.CurrentThread.CurrentCulture = culture; }
    }

    [Theory]
    [InlineData(1440, 1.0)]
    [InlineData(2160, 1.5)]
    [InlineData(2880, 2.0)]
    [InlineData(3600, 2.5)]
    public void A_minute_is_the_rendered_day_height_over_the_minutes_of_a_day(double dayHeightPx, double expected)
    {
        Assert.Equal(expected, TimeGrid.PxPerMinute(dayHeightPx));
    }

    // The same pointer position is the same time at every scale: 10:30 sits 630 minutes down.
    [Theory]
    [InlineData(630.0, 1.0, 10)]
    [InlineData(945.0, 1.5, 10)]
    [InlineData(1260.0, 2.0, 10)]
    [InlineData(1575.0, 2.5, 10)]
    [InlineData(599.0, 1.0, 9)]
    [InlineData(1198.0, 2.0, 9)]
    [InlineData(600.0, 1.0, 10)]
    [InlineData(1200.0, 2.0, 10)]
    public void A_click_lands_in_the_hour_under_the_pointer_at_any_scale(double offsetY, double pxPerMinute, int hour)
    {
        Assert.Equal(hour, TimeGrid.HourAt(offsetY, pxPerMinute));
    }

    [Theory]
    [InlineData(-5.0, 1.0, 0)]
    [InlineData(1440.0, 1.0, 23)]
    [InlineData(99999.0, 2.0, 23)]
    [InlineData(500.0, 0.0, 0)]
    [InlineData(500.0, -1.0, 0)]
    [InlineData(500.0, double.NaN, 0)]
    public void A_pointer_outside_the_day_or_an_unmeasured_grid_clamps_to_a_real_hour(double offsetY, double pxPerMinute, int hour)
    {
        Assert.Equal(hour, TimeGrid.HourAt(offsetY, pxPerMinute));
    }
}

/// <summary>What the planner preview (the same grid and blocks as the calendar page) emits: only minutes, no pixels.</summary>
[Collection(LocalDateStateCollection.Name)]
public class TimeGridRenderingTests : BunitContext
{
    private static readonly DateTime Day = new(2026, 12, 7);

    private IRenderedComponent<PlannerCalendarPreview> RenderPreview(params PlanProposal[] proposals)
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton<TimeProvider>(TimeProvider.System);
        return Render<PlannerCalendarPreview>(p => p
            .Add(c => c.ContainerId, "preview")
            .Add(c => c.Proposals, proposals.ToList()));
    }

    private static PlanProposal Proposal(int hour, int minute, int minutes) => new()
    {
        CourseName = "Math",
        Start = Day.AddHours(hour).AddMinutes(minute),
        End = Day.AddHours(hour).AddMinutes(minute + minutes),
    };

    [Fact]
    public void The_grid_states_its_size_in_minutes_and_each_hour_label_sits_at_its_hour()
    {
        var cut = RenderPreview();

        Assert.Equal("--grid-minutes:1440", cut.Find(".cal-grid").GetAttribute("style"));
        var labels = cut.FindAll(".hour-label:not(.hour-label-end)").Select(l => l.GetAttribute("style")).ToList();
        Assert.Equal(24, labels.Count);
        for (var h = 0; h < 24; h++) Assert.Equal($"--at:{h * 60}", labels[h]);
    }

    [Fact]
    public void A_proposal_block_is_placed_and_sized_in_minutes()
    {
        var cut = RenderPreview(Proposal(9, 30, 90));

        var style = cut.Find(".cal-session-ghost").GetAttribute("style");
        Assert.StartsWith("--at:570;--len:90;", style);
        Assert.DoesNotContain("px", style);
        Assert.DoesNotContain("cal-session-compact", cut.Find(".cal-session-ghost").ClassName);
    }

    [Fact]
    public void A_short_proposal_is_compact_and_keeps_room_for_its_two_buttons()
    {
        var cut = RenderPreview(Proposal(9, 0, 10));

        var block = cut.Find(".cal-session-ghost");
        Assert.Contains("cal-session-compact", block.ClassName);
        Assert.StartsWith("--at:540;--len:16;", block.GetAttribute("style"));
        Assert.Equal(2, block.QuerySelectorAll("button").Length);
    }

    [Fact]
    public void A_proposal_names_its_course_and_time_in_the_tooltip_whatever_its_size()
    {
        var cut = RenderPreview(Proposal(9, 0, 10));

        Assert.Contains("Math", cut.Find(".cal-session-ghost").GetAttribute("title"));
        Assert.Contains("Math", cut.Find(".cs-name").TextContent);
    }
}
