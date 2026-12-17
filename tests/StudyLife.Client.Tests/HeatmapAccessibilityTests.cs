// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Text.RegularExpressions;
using Bunit;
using StudyLife.Client.Components.Charts;
using StudyLife.Client.Components.Stats;
using StudyLife.Client.Services;

namespace StudyLife.Client.Tests;

/// <summary>
/// Accessibility PR 8 (audit W-S8, W-V14, W-S18; owner decision): the heatmap cells are NOT focusable and not
/// interactive for assistive technology (aria-hidden, no tab stop). Their details come from an equivalent
/// control: a day list (the table), a date field (study heatmap) or a weekday and an hour (time heatmap), which
/// open the same panel a click on a cell opens. The filter chips are toggle buttons that expose aria-pressed.
/// Texts are the i18n KEYS here (bUnit has no browser to load the tables from).
/// </summary>
[Collection(LocalDateStateCollection.Name)]
public class HeatmapAccessibilityTests : IDisposable
{
    private readonly string _language = LocalDate.Language;

    public HeatmapAccessibilityTests() => LocalDate.Language = "en";

    public void Dispose() => LocalDate.Language = _language;

    private static readonly DateTime Monday = new(2026, 9, 28);

    private static StatsHeatmapCard.HeatDay Day(int offset, double hours, int level, params StatsHeatmapCard.CourseHours[] courses) =>
        new(Monday.AddDays(offset), hours, level, hours > 0 ? 1 : 0, [.. courses]);

    private static readonly StatsHeatmapCard.CourseHours Algebra = new("Algebra", "#6c8cff", 2);
    private static readonly StatsHeatmapCard.CourseHours Physics = new("Physics", "#e17055", 1);

    /// <summary>Two weeks; Tue 29.09. 2 h Algebra, Thu 1.10. 1 h Physics, the last two days are still in the future.</summary>
    private static List<List<StatsHeatmapCard.HeatDay>> TwoWeeks() =>
    [
        [Day(0, 0, 0), Day(1, 2, 3, Algebra), Day(2, 0, 0), Day(3, 1, 2, Physics), Day(4, 0, 0), Day(5, 0, 0), Day(6, 0, 0)],
        [Day(7, 0, 0), Day(8, 0, 0), Day(9, 0, 0), Day(10, 0, 0), Day(11, 0, 0), Day(12, 0, -1), Day(13, 0, -1)],
    ];

    private IRenderedComponent<StatsHeatmapCard> RenderCard(BunitContext ctx) =>
        ctx.RenderSettled<StatsHeatmapCard>(p => p
            .Add(c => c.Label, "Study heatmap")
            .Add(c => c.Weeks, TwoWeeks())
            .Add(c => c.NoSessionText, "no session")
            .Add(c => c.SessionCountFormat, "{0}")
            .Add(c => c.AllCoursesText, "All")
            .Add(c => c.CloseDetailsLabel, "Close"));

    // ---- no tab stop ------------------------------------------------------------------------------

    [Fact]
    public async Task The_day_cells_are_presentational_and_not_one_of_them_is_a_tab_stop()
    {
        await using var ctx = new BunitContext().AddChartText();

        var cut = RenderCard(ctx);

        var cells = cut.FindAll(".heatmap .heatmap-day.pickable");
        Assert.Equal(12, cells.Count);
        Assert.All(cells, c => Assert.Equal("DIV", c.TagName));
        Assert.Empty(cut.FindAll(".heatmap button, .heatmap [tabindex], .heatmap a, .heatmap [role]"));
        // The whole grid (and the legend) is inside the part that is hidden from assistive technology.
        Assert.NotNull(cut.Find(".chart-figure-visual[aria-hidden=true] .heatmap-wrap .heatmap"));
    }

    [Fact]
    public async Task The_only_tab_stops_of_the_card_are_the_chips_and_the_day_field()
    {
        await using var ctx = new BunitContext().AddChartText();

        var cut = RenderCard(ctx);

        var stops = cut.FindAll("button, input, select, a[href], [tabindex]").Select(e => e.TagName).ToList();
        // All, Algebra, Physics, the date field: four stops instead of 80+ cells.
        Assert.Equal(4, stops.Count);
        Assert.Empty(cut.FindAll(".chart-figure-visual button, .chart-figure-visual input, .chart-figure-visual [tabindex]"));
    }

    [Fact]
    public async Task The_day_list_holds_the_days_with_study_time_and_follows_the_course_filter()
    {
        await using var ctx = new BunitContext().AddChartText();
        var cut = RenderCard(ctx);

        var rows = cut.FindAll("figure tbody tr").Select(r => string.Join("|", r.Children.Select(c => c.TextContent))).ToList();
        Assert.Equal([$"{LocalDate.Short(Monday.AddDays(1))}|2h 0m|1", $"{LocalDate.Short(Monday.AddDays(3))}|1h 0m|1"], rows);
        Assert.Equal(["ColumnDate", "ColumnHours", "ColumnSessions"], cut.FindAll("figure thead th").Select(h => h.TextContent));

        cut.FindAll(".heatmap-chip")[2].Click(); // Physics only

        rows = cut.FindAll("figure tbody tr").Select(r => r.Children[0].TextContent).ToList();
        Assert.Equal([LocalDate.Short(Monday.AddDays(3))], rows);
    }

    // ---- the pointer still works ------------------------------------------------------------------

    [Fact]
    public async Task A_click_on_a_cell_still_opens_and_closes_the_day_details()
    {
        await using var ctx = new BunitContext().AddChartText();
        var cut = RenderCard(ctx);

        cut.FindAll(".heatmap-day.pickable")[1].Click();

        Assert.Equal("Algebra", cut.Find(".heatmap-detail-course-name").TextContent);
        cut.Find(".heatmap-detail-close").Click();
        Assert.Empty(cut.FindAll(".heatmap-detail"));
    }

    // ---- the equivalent control: the day field ----------------------------------------------------

    [Fact]
    public async Task Picking_a_day_in_the_date_field_opens_the_same_details_as_the_click()
    {
        await using var ctx = new BunitContext().AddChartText();
        var cut = RenderCard(ctx);
        var input = cut.Find("input[type=date]");
        Assert.Equal("2026-09-28", input.GetAttribute("min"));
        Assert.Equal("2026-10-09", input.GetAttribute("max")); // the last day that is not in the future

        input.Change("2026-10-01");

        Assert.Equal("Physics", cut.Find(".heatmap-detail-course-name").TextContent);
        Assert.Contains("1h 0m", cut.Find(".heatmap-detail-summary").TextContent);
        Assert.Equal("2026-10-01", cut.Find("input[type=date]").GetAttribute("value"));
        // The panel is a polite live region, so the details are spoken when they appear.
        Assert.Equal("polite", cut.Find(".heatmap-detail").ParentElement!.GetAttribute("aria-live"));
    }

    [Fact]
    public async Task A_day_without_sessions_says_so_and_clearing_or_a_day_outside_the_grid_closes_the_details()
    {
        await using var ctx = new BunitContext().AddChartText();
        var cut = RenderCard(ctx);

        cut.Find("input[type=date]").Change("2026-09-30");
        Assert.Equal("no session", cut.Find(".heatmap-detail-empty").TextContent);

        cut.Find("input[type=date]").Change("2026-10-11"); // still in the future: no such cell
        Assert.Empty(cut.FindAll(".heatmap-detail"));

        cut.Find("input[type=date]").Change("2026-10-01");
        cut.Find("input[type=date]").Change("");
        Assert.Empty(cut.FindAll(".heatmap-detail"));
    }

    [Fact]
    public void FindDay_finds_a_calendar_day_and_never_a_future_cell()
    {
        var weeks = TwoWeeks();

        Assert.Equal(2, StatsHeatmapCard.FindDay(weeks, new DateTime(2026, 9, 29, 15, 30, 0))!.Hours);
        Assert.Null(StatsHeatmapCard.FindDay(weeks, Monday.AddDays(12)));
        Assert.Null(StatsHeatmapCard.FindDay(weeks, Monday.AddDays(-1)));
        Assert.Null(StatsHeatmapCard.FindDay([], Monday));
    }

    [Theory]
    [InlineData("2026-10-01", 2026, 10, 1)]
    [InlineData("2026-02-28", 2026, 2, 28)]
    public void The_date_field_value_is_read_as_iso(string text, int year, int month, int day)
    {
        Assert.Equal(new DateTime(year, month, day), HeatmapDayPicker.ParseIso(text));
        Assert.Equal(text, HeatmapDayPicker.Iso(new DateTime(year, month, day, 23, 59, 0)));
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("1.10.2026")]
    [InlineData("2026-13-01")]
    public void An_incomplete_or_invalid_date_field_value_is_no_date(string? text)
    {
        Assert.Null(HeatmapDayPicker.ParseIso(text));
        Assert.Equal("", HeatmapDayPicker.Iso(null));
    }

    // ---- the chips are toggle buttons -------------------------------------------------------------

    [Fact]
    public async Task The_filter_chips_expose_aria_pressed_and_keep_the_check_mark_class()
    {
        await using var ctx = new BunitContext().AddChartText();
        var cut = RenderCard(ctx);
        var chips = cut.FindAll(".heatmap-chip");
        Assert.Equal(3, chips.Count);
        Assert.All(chips, c => Assert.Equal("BUTTON", c.TagName));
        Assert.All(chips, c => Assert.Contains("mark-on", c.ClassName));
        Assert.Equal(["true", "false", "false"], chips.Select(c => c.GetAttribute("aria-pressed")));

        chips[1].Click();

        Assert.Equal(["false", "true", "false"], cut.FindAll(".heatmap-chip").Select(c => c.GetAttribute("aria-pressed")));
        Assert.Contains("active", cut.FindAll(".heatmap-chip")[1].ClassName);

        cut.FindAll(".heatmap-chip")[1].Click(); // the same chip again clears the filter
        Assert.Equal(["true", "false", "false"], cut.FindAll(".heatmap-chip").Select(c => c.GetAttribute("aria-pressed")));

        cut.FindAll(".heatmap-chip")[2].Click();
        cut.FindAll(".heatmap-chip")[0].Click(); // "All"
        Assert.Equal(["true", "false", "false"], cut.FindAll(".heatmap-chip").Select(c => c.GetAttribute("aria-pressed")));
    }

    // ---- the time-of-day heatmap ------------------------------------------------------------------

    private static StatsTimeHeatmapCard.TimeHeatCell Cell(string weekday, int hour, double hours, params StatsHeatmapCard.CourseHours[] courses) =>
        new(weekday, hour, hours, hours > 0 ? 3 : 0, hours > 0 ? 2 : 0, [.. courses]);

    /// <summary>Seven weekdays x 24 hours; Tuesday 09:00 has 2 h of Algebra, Friday 20:00 has 1 h of Physics.</summary>
    private static List<List<StatsTimeHeatmapCard.TimeHeatCell>> Grid()
    {
        var names = new[] { "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun" };
        return names.Select((name, w) => Enumerable.Range(0, 24).Select(h =>
            w == 1 && h == 9 ? Cell(name, h, 2, Algebra) :
            w == 4 && h == 20 ? Cell(name, h, 1, Physics) :
            Cell(name, h, 0)).ToList()).ToList();
    }

    private IRenderedComponent<StatsTimeHeatmapCard> RenderTimeCard(BunitContext ctx) =>
        ctx.RenderSettled<StatsTimeHeatmapCard>(p => p
            .Add(c => c.Label, "Time of day")
            .Add(c => c.Rows, Grid())
            .Add(c => c.NoSessionText, "no session")
            .Add(c => c.SessionCountFormat, "{0}")
            .Add(c => c.TooltipFormat, "{0}, {1}:00 · {2}"));

    [Fact]
    public async Task The_time_cells_are_presentational_and_the_card_has_only_the_two_selects_as_tab_stops()
    {
        await using var ctx = new BunitContext().AddChartText();

        var cut = RenderTimeCard(ctx);

        var cells = cut.FindAll(".time-heatmap .time-heatmap-cell.pickable");
        Assert.Equal(168, cells.Count);
        Assert.All(cells, c => Assert.Equal("DIV", c.TagName));
        Assert.Empty(cut.FindAll(".time-heatmap button, .time-heatmap [tabindex], .time-heatmap [role]"));
        Assert.Equal(2, cut.FindAll("button, input, select, a[href], [tabindex]").Count);
        Assert.NotNull(cut.Find(".chart-figure-visual[aria-hidden=true] .time-heatmap-wrap"));
    }

    [Fact]
    public async Task The_time_list_holds_the_slots_with_study_time()
    {
        await using var ctx = new BunitContext().AddChartText();

        var cut = RenderTimeCard(ctx);

        var rows = cut.FindAll("figure tbody tr").Select(r => string.Join("|", r.Children.Select(c => c.TextContent))).ToList();
        Assert.Equal(2, rows.Count);
        Assert.StartsWith("Tue|", rows[0]);
        Assert.EndsWith("|2h 0m|2", rows[0]);
        Assert.StartsWith("Fri|", rows[1]);
        Assert.Equal(["ColumnWeekday", "ColumnTimeOfDay", "ColumnHours", "ColumnSessions"], cut.FindAll("figure thead th").Select(h => h.TextContent));
    }

    [Fact]
    public async Task Choosing_a_weekday_and_an_hour_opens_the_same_details_as_the_click()
    {
        await using var ctx = new BunitContext().AddChartText();
        var cut = RenderTimeCard(ctx);
        var selects = cut.FindAll(".heatmap-picker select");
        Assert.Equal(2, selects.Count);
        Assert.Equal(8, selects[0].QuerySelectorAll("option").Length); // the label and seven weekdays
        Assert.Equal(25, selects[1].QuerySelectorAll("option").Length); // the label and 24 hours

        selects[0].Change("1"); // Tuesday: one of the two is not enough
        Assert.Empty(cut.FindAll(".heatmap-detail"));
        cut.FindAll(".heatmap-picker select")[1].Change("9");

        Assert.Equal("Algebra", cut.Find(".heatmap-detail-course-name").TextContent);
        Assert.StartsWith("Tue,", cut.Find(".heatmap-detail-date").TextContent);
        Assert.Equal("polite", cut.Find(".heatmap-detail").ParentElement!.GetAttribute("aria-live"));
        Assert.Equal("1", cut.FindAll(".heatmap-picker select")[0].QuerySelector("option[selected]")!.GetAttribute("value"));

        cut.FindAll(".heatmap-picker select")[1].Change(""); // back to no hour: the panel closes
        Assert.Empty(cut.FindAll(".heatmap-detail"));
    }

    [Fact]
    public async Task A_click_on_a_time_cell_still_opens_the_details_and_moves_the_selects()
    {
        await using var ctx = new BunitContext().AddChartText();
        var cut = RenderTimeCard(ctx);

        cut.FindAll(".time-heatmap-cell.pickable")[4 * 24 + 20].Click(); // Friday 20:00

        Assert.Equal("Physics", cut.Find(".heatmap-detail-course-name").TextContent);
        var selected = cut.FindAll(".heatmap-picker select").Select(s => s.QuerySelector("option[selected]")!.GetAttribute("value")).ToList();
        Assert.Equal(["4", "20"], selected);
    }

    [Fact]
    public void FindCell_and_the_slot_helpers_handle_every_input()
    {
        var rows = Grid();

        Assert.Equal(2, StatsTimeHeatmapCard.FindCell(rows, new ChartSlot(1, 9))!.Hours);
        Assert.Equal("Sun", StatsTimeHeatmapCard.FindCell(rows, new ChartSlot(6, 23))!.WeekdayLabel);
        Assert.Null(StatsTimeHeatmapCard.FindCell(rows, new ChartSlot(7, 0)));
        Assert.Null(StatsTimeHeatmapCard.FindCell(rows, new ChartSlot(-1, 0)));
        Assert.Null(StatsTimeHeatmapCard.FindCell(rows, new ChartSlot(0, 24)));

        Assert.Equal(new ChartSlot(3, 7), HeatmapSlotPicker.SlotOf(3, 7));
        Assert.Null(HeatmapSlotPicker.SlotOf(3, null));
        Assert.Null(HeatmapSlotPicker.SlotOf(null, 7));
        Assert.Equal(5, HeatmapSlotPicker.ParseIndex("5", 7));
        Assert.Null(HeatmapSlotPicker.ParseIndex("7", 7));
        Assert.Null(HeatmapSlotPicker.ParseIndex("-1", 7));
        Assert.Null(HeatmapSlotPicker.ParseIndex("", 7));
        Assert.Null(HeatmapSlotPicker.ParseIndex(null, 7));
        Assert.Null(HeatmapSlotPicker.ParseIndex("x", 7));
    }

    // ---- the stylesheet contracts -----------------------------------------------------------------

    private static string RepoFile(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "StudyLife.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine([dir!.FullName, .. parts]));
    }

    private static string Css(string name) => RepoFile("src", "StudyLife.Client", "wwwroot", "css", name);

    [Fact]
    public void The_heatmap_levels_use_the_data_ramp_and_nothing_else()
    {
        var stats = Css("stats.css");

        for (var level = 0; level <= 4; level++)
        {
            Assert.Matches(new Regex($@"\.heatmap-day\.level-{level}\s*\{{\s*background:\s*var\(--data-{level}\);\s*\}}"), stats);
            Assert.Matches(new Regex($@"\.time-heatmap-cell\.level-{level}\s*\{{\s*background:\s*var\(--data-{level}\);\s*\}}"), stats);
        }
        // Light, dark and both light blocks define the ramp.
        var tokens = Regex.Matches(Css("base.css"), @"--data-1:");
        Assert.Equal(3, tokens.Count);
    }

    [Fact]
    public void The_pointer_target_token_and_the_hit_area_utility_exist_and_do_not_change_the_layout()
    {
        Assert.Contains("--target-min: 24px;", Css("base.css"));
        var shared = Css("shared.css");
        Assert.Contains(".hit-area { position: relative; }", shared);
        var after = Regex.Match(shared, @"\.hit-area::after\s*\{([^}]*)\}").Groups[1].Value;
        Assert.Contains("position: absolute;", after);
        Assert.Contains("width: max(100%, var(--target-min));", after);
        Assert.Contains("height: max(100%, var(--target-min));", after);
    }

    [Theory]
    [InlineData("Components/Calendar/PlannerProposalBlock.razor", "cs-ghost-confirm hit-area")]
    [InlineData("Components/Calendar/PlannerProposalBlock.razor", "cs-ghost-remove hit-area")]
    [InlineData("Components/Setup/SetupCourseCard.razor", "topic-pill clickable hit-area")]
    [InlineData("Components/Setup/StudyProgramCourseForm.razor", "apm-swatch hit-area")]
    [InlineData("Components/Stats/StatsHeatmapCard.razor", "heatmap-detail-close hit-area")]
    [InlineData("Components/Stats/StatsTimeHeatmapCard.razor", "heatmap-detail-close hit-area")]
    public void The_small_targets_carry_the_hit_area_class(string file, string classes)
    {
        Assert.Contains(classes, RepoFile(["src", "StudyLife.Client", .. file.Split('/')]));
    }

    [Fact]
    public void The_two_planner_buttons_are_far_enough_apart_that_their_hit_areas_do_not_overlap()
    {
        var planner = Css("planner.css");

        // 18px buttons + 6px gap = 24px between centres; the compact 14px buttons + 10px gap too.
        Assert.Matches(new Regex(@"\.cs-ghost-actions\s*\{[^}]*gap:\s*6px"), planner);
        Assert.Matches(new Regex(@"\.cal-session-compact \.cs-ghost-actions\s*\{[^}]*gap:\s*10px"), planner);
    }
}
