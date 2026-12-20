// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using Bunit;
using Microsoft.Extensions.DependencyInjection;
using StudyLife.Client.Components.Calendar;
using StudyLife.Client.Models;
using StudyLife.Client.Pages;
using StudyLife.Client.Services;
using StudyLife.Shared;

namespace StudyLife.Client.Tests;

/// <summary>
/// The week grid scrolls inside its own container. A scroll container without focusable children is
/// out of reach for the keyboard (WCAG 2.1.1; axe: scrollable-region-focusable, which only fires while
/// the grid happens to overflow), so the container itself is a focusable region named by a visible
/// heading. These tests pin the markup, so the rule does not depend on the viewport size.
/// </summary>
public class CalendarGridRegionTests : ConsentBunitTest
{
    [Fact]
    public void The_calendar_grid_is_a_focusable_region_named_by_the_week_label()
    {
        var server = new ScriptedServer()
            .OnJson("GET api/settings", new UserSettings())
            .OnJson("GET api/courses", new[] { new CourseDto { Id = 1, Name = "Math", Icon = "M" } })
            .OnJson("GET api/sessions", Array.Empty<StudySession>());
        AiConsentFixtures.Register(Ctx, server);
        Services.AddSingleton<INativeIcsIntake>(new NoNativeIcsIntake());
        Ctx.JSInterop.Setup<bool>("isNarrowViewport").SetResult(false);

        var cut = Render<Calendar>();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".day-body")), ChainTimeout);

        var grid = cut.Find("#cal-outer");
        Assert.Equal("region", grid.GetAttribute("role"));
        Assert.Equal("0", grid.GetAttribute("tabindex"));
        var labelId = grid.GetAttribute("aria-labelledby");
        Assert.False(string.IsNullOrEmpty(labelId));
        var label = cut.Find("#" + labelId);
        Assert.Equal("H2", label.TagName);
        Assert.False(string.IsNullOrWhiteSpace(label.TextContent));
    }

    [Fact]
    public void The_planner_preview_grid_is_a_focusable_region_named_by_the_given_heading()
    {
        Ctx.JSInterop.Mode = JSRuntimeMode.Loose;

        var cut = Render<PlannerCalendarPreview>(p => p
            .Add(c => c.ContainerId, "preview")
            .Add(c => c.LabelledBy, "preview-heading"));

        var grid = cut.Find("#preview");
        Assert.Equal("region", grid.GetAttribute("role"));
        Assert.Equal("0", grid.GetAttribute("tabindex"));
        Assert.Equal("preview-heading", grid.GetAttribute("aria-labelledby"));
    }
}
