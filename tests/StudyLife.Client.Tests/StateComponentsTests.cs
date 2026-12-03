// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using StudyLife.Client.Components.Dashboard;
using StudyLife.Client.Components.Focus;
using StudyLife.Client.Components.Stats;
using StudyLife.Client.Models;
using StudyLife.Client.Services;
using StudyLife.Client.Shared;

namespace StudyLife.Client.Tests;

/// <summary>
/// Accessibility PR 6 (audit W-S9, W-S12, W-S18, W-V15): state is exposed to assistive technology and
/// is not carried by colour alone. The shared building blocks (ToggleButton, SegmentedControl, Tabs, Icon)
/// and the call sites that were migrated onto them.
/// </summary>
public class StateComponentsTests : IDisposable
{
    private readonly BunitContext _ctx = new();

    public StateComponentsTests() => _ctx.JSInterop.Mode = JSRuntimeMode.Loose;

    public void Dispose() => _ctx.Dispose();

    // ---- RovingFocus: the pure index math --------------------------------------------------------

    [Theory]
    [InlineData("ArrowRight", 0, 3, 1)]
    [InlineData("ArrowRight", 2, 3, 0)] // wraps to the first
    [InlineData("ArrowDown", 1, 3, 2)]
    [InlineData("ArrowLeft", 1, 3, 0)]
    [InlineData("ArrowLeft", 0, 3, 2)] // wraps to the last
    [InlineData("ArrowUp", 0, 3, 2)]
    [InlineData("Home", 2, 3, 0)]
    [InlineData("End", 0, 3, 2)]
    [InlineData("ArrowRight", -1, 3, 0)] // nothing focused yet
    public void RovingFocus_moves_to_the_expected_item(string key, int current, int count, int expected) =>
        Assert.Equal(expected, RovingFocus.Target(key, current, count));

    [Theory]
    [InlineData("Enter")]
    [InlineData("a")]
    [InlineData("Tab")]
    [InlineData(null)]
    public void RovingFocus_ignores_other_keys(string? key)
    {
        Assert.Null(RovingFocus.Target(key, 0, 3));
        Assert.False(RovingFocus.IsNavigationKey(key));
    }

    [Fact]
    public void RovingFocus_has_nowhere_to_go_without_items() => Assert.Null(RovingFocus.Target("Home", 0, 0));

    // ---- ToggleButton ---------------------------------------------------------------------------

    [Fact]
    public void ToggleButton_exposes_its_state_and_follows_the_owner()
    {
        var pressed = false;
        var cut = _ctx.Render<ToggleButton>(p => p
            .Add(c => c.Pressed, pressed)
            .Add(c => c.OnClick, () => pressed = !pressed)
            .AddChildContent("Mon"));

        Assert.Equal("false", cut.Find("button").GetAttribute("aria-pressed"));

        cut.Find("button").Click();
        Assert.True(pressed);
        cut.Render(p => p.Add(c => c.Pressed, pressed));

        Assert.Equal("true", cut.Find("button").GetAttribute("aria-pressed"));
        Assert.Equal("button", cut.Find("button").GetAttribute("type"));
    }

    // ---- Icon -----------------------------------------------------------------------------------

    [Fact]
    public void Icon_is_hidden_from_assistive_technology_by_default()
    {
        var cut = _ctx.Render<Icon>(p => p.Add(c => c.Glyph, "◈").Add(c => c.Class, "nav-icon"));

        var span = cut.Find("span.nav-icon");
        Assert.Equal("true", span.GetAttribute("aria-hidden"));
        Assert.Equal("◈", span.TextContent);
        Assert.Empty(cut.FindAll(".visually-hidden"));
    }

    [Fact]
    public void Icon_with_a_label_adds_visually_hidden_text_and_stays_hidden_itself()
    {
        var cut = _ctx.Render<Icon>(p => p.Add(c => c.Glyph, "●").Add(c => c.Label, "timer running"));

        Assert.Equal("true", cut.Find("span[aria-hidden]").GetAttribute("aria-hidden"));
        Assert.Equal("timer running", cut.Find(".visually-hidden").TextContent);
    }

    // ---- SegmentedControl -----------------------------------------------------------------------

    private IRenderedComponent<SegmentedControl<string>> Segmented(string value, Action<string>? changed = null) =>
        _ctx.Render<SegmentedControl<string>>(p => p
            .Add(c => c.Options, [new SegmentOption<string>("week", "Week"), new SegmentOption<string>("day", "Day", "📅", "opt-icon")])
            .Add(c => c.Value, value)
            .Add(c => c.AriaLabel, "View")
            .Add(c => c.Class, "cal-view-switch")
            .Add(c => c.ButtonClass, "cal-view-opt")
            .Add(c => c.ValueChanged, v => changed?.Invoke(v)));

    [Fact]
    public void SegmentedControl_is_a_named_group_with_exactly_one_pressed_button()
    {
        var cut = Segmented("day");

        var group = cut.Find("div.cal-view-switch");
        Assert.Equal("group", group.GetAttribute("role"));
        Assert.Equal("View", group.GetAttribute("aria-label"));
        var buttons = cut.FindAll("button.cal-view-opt");
        Assert.Equal(["false", "true"], buttons.Select(b => b.GetAttribute("aria-pressed")!).ToArray());
        // The existing look hangs on the .active class: only the chosen segment has it.
        Assert.False(buttons[0].ClassList.Contains("active"));
        Assert.True(buttons[1].ClassList.Contains("active"));
        // The decorative glyph is hidden, the name is the text.
        Assert.Equal("true", buttons[1].QuerySelector(".opt-icon")!.GetAttribute("aria-hidden"));
    }

    [Fact]
    public void SegmentedControl_reports_the_clicked_value()
    {
        string? chosen = null;
        var cut = Segmented("week", v => chosen = v);

        cut.FindAll("button.cal-view-opt")[1].Click();

        Assert.Equal("day", chosen);
    }

    // ---- Tabs -----------------------------------------------------------------------------------

    private IReadOnlyList<TabItem> Items =>
        [new("exam", "Exam Planner", "🎯"), new("week", "Weekly Plan"), new("third", "Third")];

    private IRenderedComponent<Tabs> RenderTabs(string? selected, Action<string> changed) =>
        _ctx.Render<Tabs>(p => p
            .Add(c => c.Items, Items)
            .Add(c => c.Selected, selected)
            .Add(c => c.SelectedChanged, id => changed(id))
            .Add(c => c.AriaLabel, "Planner mode")
            .Add(c => c.IdPrefix, "t")
            .Add(c => c.ListClass, "planner-tabs")
            .Add(c => c.TabClass, "planner-tab")
            .Add(c => c.ChildContent, id => (RenderFragment)(b => b.AddContent(0, $"content of {id}"))));

    [Fact]
    public void Tabs_follow_the_ARIA_tabs_pattern()
    {
        var cut = RenderTabs("week", _ => { });

        var list = cut.Find("[role=tablist]");
        Assert.Equal("Planner mode", list.GetAttribute("aria-label"));
        var tabs = cut.FindAll("[role=tab]");
        Assert.Equal(3, tabs.Count);
        Assert.Equal(["false", "true", "false"], tabs.Select(t => t.GetAttribute("aria-selected")!).ToArray());
        // Roving tabindex: only the chosen tab is in the tab order.
        Assert.Equal(["-1", "0", "-1"], tabs.Select(t => t.GetAttribute("tabindex")!).ToArray());
        // Tab and panel point at each other.
        var panel = cut.Find("[role=tabpanel]");
        Assert.All(tabs, t => Assert.Equal(panel.Id, t.GetAttribute("aria-controls")));
        Assert.Equal(tabs[1].Id, panel.GetAttribute("aria-labelledby"));
        Assert.Equal("content of week", panel.TextContent);
        Assert.True(tabs[1].ClassList.Contains("active"));
        Assert.Equal("true", tabs[0].QuerySelector("[aria-hidden]")!.GetAttribute("aria-hidden")); // the 🎯 glyph
    }

    [Fact]
    public void Tabs_fall_back_to_the_first_tab_when_nothing_is_selected()
    {
        var cut = RenderTabs(null, _ => { });

        Assert.Equal("true", cut.FindAll("[role=tab]")[0].GetAttribute("aria-selected"));
        Assert.Equal("content of exam", cut.Find("[role=tabpanel]").TextContent);
    }

    [Fact]
    public void Tabs_choose_a_tab_on_click()
    {
        string? chosen = null;
        var cut = RenderTabs("exam", id => chosen = id);

        cut.FindAll("[role=tab]")[1].Click();

        Assert.Equal("week", chosen);
        Assert.Equal("content of week", cut.Find("[role=tabpanel]").TextContent);
    }

    [Theory]
    [InlineData("exam", "ArrowRight", "week")]
    [InlineData("exam", "ArrowLeft", "third")] // wraps
    [InlineData("third", "ArrowRight", "exam")] // wraps
    [InlineData("week", "Home", "exam")]
    [InlineData("week", "End", "third")]
    [InlineData("week", "ArrowDown", "third")]
    public void Tabs_move_the_choice_and_the_focus_with_the_keys(string from, string key, string expected)
    {
        string? chosen = null;
        var cut = RenderTabs(from, id => chosen = id);
        var fromTab = cut.FindAll("[role=tab]").Single(t => t.GetAttribute("aria-selected") == "true");

        fromTab.KeyDown(new KeyboardEventArgs { Key = key });

        Assert.Equal(expected, chosen);
        Assert.Equal(expected, cut.Find("[role=tabpanel]").TextContent.Replace("content of ", ""));
        Assert.Equal("true", cut.Find($"#tab-t-{expected}").GetAttribute("aria-selected"));
        // The focus moved to the new tab (one focus call after the first render's import).
        Assert.Contains(_ctx.JSInterop.Invocations, i => i.Identifier == "Blazor._internal.domWrapper.focus");
    }

    [Theory]
    [InlineData("Enter", false, false)]
    [InlineData("a", false, false)]
    [InlineData("ArrowRight", true, false)] // Ctrl+Right belongs to the browser
    [InlineData("ArrowLeft", false, true)] // Alt+Left is "back"
    public void Tabs_ignore_other_and_modified_keys(string key, bool ctrl, bool alt)
    {
        string? chosen = null;
        var cut = RenderTabs("exam", id => chosen = id);

        cut.FindAll("[role=tab]")[0].KeyDown(new KeyboardEventArgs { Key = key, CtrlKey = ctrl, AltKey = alt });

        Assert.Null(chosen);
        Assert.DoesNotContain(_ctx.JSInterop.Invocations, i => i.Identifier == "Blazor._internal.domWrapper.focus");
    }

    [Fact]
    public void Two_Tabs_never_share_an_id()
    {
        var a = _ctx.Render<Tabs>(p => p.Add(c => c.Items, Items));
        var b = _ctx.Render<Tabs>(p => p.Add(c => c.Items, Items));

        Assert.NotEqual(a.Find("[role=tabpanel]").Id, b.Find("[role=tabpanel]").Id);
    }

    // ---- migrated call sites --------------------------------------------------------------------

    [Fact]
    public void The_theme_choice_is_a_named_group_of_pressed_buttons()
    {
        string? chosen = null;
        var cut = _ctx.Render<StudyLife.Client.Components.Setup.SetupThemeCard>(p => p
            .Add(c => c.Label, "Theme").Add(c => c.Theme, "dark")
            .Add(c => c.SystemText, "System").Add(c => c.LightText, "Light").Add(c => c.DarkText, "Dark")
            .Add(c => c.OnThemeSelected, v => chosen = v));

        Assert.Equal("Theme", cut.Find("[role=group]").GetAttribute("aria-label"));
        var buttons = cut.FindAll("button.theme-opt");
        Assert.Equal(["false", "false", "true"], buttons.Select(b => b.GetAttribute("aria-pressed")!).ToArray());

        buttons[1].Click();
        Assert.Equal("light", chosen);
    }

    [Fact]
    public void A_hidden_course_in_the_calendar_filter_is_not_pressed()
    {
        var cut = _ctx.Render<StudyLife.Client.Components.Calendar.CalendarFilterRow>(p => p
            .Add(c => c.PillsLabel, "Show courses")
            .Add(c => c.Courses, [new StudyLife.Shared.CourseDto { Id = 1, Code = "ML", Color = "#123456", Icon = "🧠" },
                                  new StudyLife.Shared.CourseDto { Id = 2, Code = "DB", Color = "#654321", Icon = "🗄" }])
            .Add(c => c.HiddenCourseIds, [2]));

        Assert.Equal("Show courses", cut.Find(".cal-filter-pills").GetAttribute("aria-label"));
        var pills = cut.FindAll("button.cal-filter-pill");
        Assert.Equal(["true", "false"], pills.Select(b => b.GetAttribute("aria-pressed")!).ToArray());
        // The check mark utility hangs on the same class + state.
        Assert.All(pills, b => Assert.True(b.ClassList.Contains("mark-on")));
    }

    [Fact]
    public void The_ambient_sound_button_is_a_disclosure_for_its_popover()
    {
        IRenderedComponent<FocusAmbientControl> Render(bool open) => _ctx.Render<FocusAmbientControl>(p => p
            .Add(c => c.IsOpen, open).Add(c => c.SoundType, "rain").Add(c => c.AmbientSoundTitle, "Ambient sound")
            .Add(c => c.OffLabel, "Off").Add(c => c.RainLabel, "Rain"));

        var closed = Render(false);
        var toggle = closed.Find("button.ambient-toggle");
        Assert.Equal("false", toggle.GetAttribute("aria-expanded"));
        Assert.Empty(closed.FindAll(".ambient-popover"));

        var open = Render(true);
        toggle = open.Find("button.ambient-toggle");
        Assert.Equal("true", toggle.GetAttribute("aria-expanded"));
        var popover = open.Find(".ambient-popover");
        Assert.Equal(popover.Id, toggle.GetAttribute("aria-controls"));
        var options = open.FindAll("button.ambient-option");
        Assert.Equal("true", options.Single(b => b.TextContent == "Rain").GetAttribute("aria-pressed"));
        Assert.Equal("false", options.Single(b => b.TextContent == "Off").GetAttribute("aria-pressed"));
    }

    [Fact]
    public void The_timer_mode_switcher_exposes_the_current_mode()
    {
        TimerMode Mode(int id, string name) => new() { Id = id, Name = name, Emoji = "🍅", FocusMinutes = 25, Rounds = 4, GradientFrom = "#111", GradientTo = "#222" };
        var cut = _ctx.Render<FocusModeSwitcher>(p => p
            .Add(c => c.Label, "Timer mode").Add(c => c.CurrentModeId, 2)
            .Add(c => c.Modes, [Mode(1, "Classic"), Mode(2, "Flow")]));

        Assert.Equal("Timer mode", cut.Find("[role=group]").GetAttribute("aria-label"));
        Assert.Equal(["false", "true"], cut.FindAll("button.mode-opt").Select(b => b.GetAttribute("aria-pressed")!).ToArray());
        Assert.All(cut.FindAll(".mo-emoji"), e => Assert.Equal("true", e.GetAttribute("aria-hidden")));
    }

    [Fact]
    public void The_round_dots_are_decoration_and_the_round_is_text()
    {
        var cut = _ctx.Render<FocusTimerDisplay>(p => p
            .Add(c => c.CurrentMode, new TimerMode { Id = 1, Name = "Classic", Emoji = "🍅", FocusMinutes = 25, Rounds = 4 })
            .Add(c => c.CurrentRound, 2)
            .Add(c => c.RoundFormat, "Round {0} of {1}"));

        var dots = cut.FindAll(".round-dot");
        Assert.Equal(4, dots.Count);
        Assert.All(dots, d => Assert.Equal("true", d.GetAttribute("aria-hidden")));
        Assert.Equal(["done", "active"], new[] { dots[0], dots[1] }.Select(d => d.ClassList.Single(c => c is "done" or "active")).ToArray());
        Assert.Equal("Round 2 of 4", cut.Find(".timer-round .visually-hidden").TextContent);
    }

    [Fact]
    public void A_goal_week_says_met_or_missed_in_words()
    {
        var cut = _ctx.Render<StatsGoalHistoryCard>(p => p
            .Add(c => c.Label, "History").Add(c => c.SummaryFormat, "{0} of {1}")
            .Add(c => c.MetText, "goal met").Add(c => c.MissedText, "goal missed")
            .Add(c => c.Weeks, [new(new DateTime(2026, 11, 2), true, 12), new(new DateTime(2026, 11, 9), false, 3)]));

        var dots = cut.FindAll(".goal-dot");
        Assert.EndsWith("goal met", dots[0].QuerySelector(".visually-hidden")!.TextContent);
        Assert.EndsWith("goal missed", dots[1].QuerySelector(".visually-hidden")!.TextContent);
        // The check mark of a met week is drawn by the shared utility, not by colour.
        Assert.True(dots[0].ClassList.Contains("is-on"));
        Assert.False(dots[1].ClassList.Contains("is-on"));
    }

    [Fact]
    public void A_streak_day_says_whether_it_was_studied()
    {
        var cut = _ctx.Render<DashboardTodayRingCard>(p => p
            .Add(c => c.StudiedText, "studied").Add(c => c.NotStudiedText, "not studied").Add(c => c.TodayText, "today")
            .Add(c => c.StreakStrip, [new("Mon", true, false), new("Tue", false, true)]));

        var texts = cut.FindAll(".streak-day .visually-hidden").Select(e => e.TextContent).ToArray();
        Assert.Equal(["Mon, studied", "Tue, today, not studied"], texts);
        Assert.True(cut.FindAll(".streak-dot")[0].ClassList.Contains("is-on"));
        Assert.False(cut.FindAll(".streak-dot")[1].ClassList.Contains("is-on"));
    }

    [Fact]
    public void An_achievement_badge_says_unlocked_or_locked()
    {
        var cut = _ctx.Render<DashboardAchievementsCard>(p => p
            .Add(c => c.UnlockedText, "unlocked").Add(c => c.LockedText, "locked")
            .Add(c => c.Achievements, [new("🎯", "A", true, 4, 2), new("⏱", "B", false, 40, 100)]));

        var texts = cut.FindAll(".achievement-badge .visually-hidden").Select(e => e.TextContent).ToArray();
        Assert.Equal([", unlocked", ", locked (40/100)"], texts);
        Assert.All(cut.FindAll(".achievement-icon"), e => Assert.Equal("true", e.GetAttribute("aria-hidden")));
    }

    [Fact]
    public void An_urgent_goal_says_so_in_words()
    {
        _ctx.Services.AddSingleton(TimeProvider.System);
        var today = TimeProvider.System.LocalToday();
        var cut = _ctx.Render<DashboardUpcomingGoalsCard>(p => p
            .Add(c => c.InDaysFormat, "in {0}").Add(c => c.OverdueByDaysFormat, "{0} late")
            .Add(c => c.UrgentText, "due very soon or overdue").Add(c => c.SoonText, "due soon")
            .Add(c => c.Goals, [new("Urgent", today.AddDays(1)), new("Soon", today.AddDays(6)), new("Later", today.AddDays(30))]));

        var rows = cut.FindAll(".exam-row");
        Assert.Equal("due very soon or overdue", rows[0].QuerySelector(".visually-hidden")!.TextContent.Trim(' ', ','));
        Assert.Equal("due soon", rows[1].QuerySelector(".visually-hidden")!.TextContent.Trim(' ', ','));
        Assert.Null(rows[2].QuerySelector(".visually-hidden"));
    }
}
