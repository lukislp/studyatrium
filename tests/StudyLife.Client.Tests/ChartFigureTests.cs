// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using StudyLife.Client.Components.Charts;
using StudyLife.Client.Components.Dashboard;
using StudyLife.Client.Components.Stats;
using StudyLife.Client.Services;

namespace StudyLife.Client.Tests;

/// <summary>
/// Accessibility PR 8 (audit W-S8, WCAG 1.1.1 / 1.3.1): the pure builders of a chart's text alternative (the
/// summary sentence, the table rows, the series texture) and ChartFigure itself, which hides the drawing from
/// assistive technology and puts the summary and the data table in its place. Texts are the i18n KEYS here (bUnit
/// has no browser to load the tables from), so the caption and the column titles read as their keys.
/// </summary>
public class ChartSummaryTests
{
    private static ChartPoint P(string label, string value, double number) => new(label, value, number);

    [Fact]
    public void The_summary_names_the_count_the_highest_and_the_lowest_value()
    {
        var points = new[] { P("Mon", "1h", 1), P("Tue", "4h", 4), P("Wed", "0h", 0), P("Thu", "2h", 2) };

        var summary = ChartSummary.Describe("{0} values, highest {1} ({2}), lowest {3} ({4})", points);

        Assert.Equal("4 values, highest Tue (4h), lowest Wed (0h)", summary);
    }

    [Fact]
    public void A_tie_keeps_the_first_value_in_chart_order()
    {
        var points = new[] { P("a", "3", 3), P("b", "3", 3), P("c", "1", 1), P("d", "1", 1) };

        Assert.Equal("a c", ChartSummary.Describe("{1} {3}", points));
    }

    [Fact]
    public void One_value_is_both_the_highest_and_the_lowest()
    {
        Assert.Equal("1:x:x", ChartSummary.Describe("{0}:{1}:{3}", [P("x", "5", 5)]));
    }

    [Fact]
    public void Nothing_to_describe_or_a_template_that_is_not_loaded_gives_no_summary()
    {
        Assert.Equal("", ChartSummary.Describe("{0}", []));
        Assert.Equal("", ChartSummary.Describe("", [P("x", "1", 1)]));
        Assert.Equal("", ChartSummary.Describe(null, [P("x", "1", 1)]));
    }

    [Fact]
    public void The_count_is_written_without_a_group_separator_whatever_the_process_culture()
    {
        var points = Enumerable.Range(0, 1200).Select(i => P("p" + i, "v", i)).ToList();

        Assert.Equal("1200", ChartSummary.Describe("{0}", points));
    }

    [Theory]
    [InlineData(0, "")]
    [InlineData(1, "series-pat-1")]
    [InlineData(5, "series-pat-5")]
    [InlineData(6, "")]
    [InlineData(7, "series-pat-1")]
    [InlineData(-1, "series-pat-5")]
    public void The_first_series_stays_plain_and_the_next_ones_get_a_texture_that_cycles(int index, string expected)
    {
        Assert.Equal(expected, ChartPatterns.ClassFor(index));
    }

    [Fact]
    public void A_table_from_points_has_a_label_and_a_value_column_and_one_row_per_point()
    {
        var table = ChartTable.FromPoints(ChartColumn.Week, ChartColumn.Hours, [P("28/09", "2h 30m", 2.5), P("05/10", "0h", 0)]);

        Assert.Equal([ChartColumn.Week, ChartColumn.Hours], table.Columns);
        Assert.Equal(2, table.Rows.Count);
        Assert.Equal(["28/09", "2h 30m"], table.Rows[0].Cells);
        Assert.False(table.IsEmpty);
    }

    [Fact]
    public void A_table_without_rows_is_empty_and_the_shared_empty_table_has_no_columns()
    {
        Assert.True(ChartTable.Empty.IsEmpty);
        Assert.Empty(ChartTable.Empty.Columns);
        Assert.True(ChartTable.FromPoints(ChartColumn.Item, ChartColumn.Value, []).IsEmpty);
    }

    [Fact]
    public void A_table_can_have_any_number_of_columns()
    {
        var table = ChartTable.Of([ChartColumn.Date, ChartColumn.Course, ChartColumn.Grade],
            [ChartRow.Of("01.10.", "Algebra", "1.3")]);

        Assert.Equal(3, table.Columns.Count);
        Assert.Equal(["01.10.", "Algebra", "1.3"], table.Rows[0].Cells);
    }

    [Fact]
    public void Every_column_maps_to_its_own_title_in_the_text_table()
    {
        // A column added to the enum without a title would fall back to "Item" and be wrong in silence.
        var type = typeof(StudyLife.Client.I18nText.ChartText);
        var text = new StudyLife.Client.I18nText.ChartText();
        foreach (var column in Enum.GetValues<ChartColumn>())
        {
            var member = type.GetField("Column" + column);
            Assert.True(member is not null, $"ChartText has no Column{column}");
            member!.SetValue(text, "Column" + column);
        }

        foreach (var column in Enum.GetValues<ChartColumn>())
        {
            Assert.Equal("Column" + column, ChartColumnLabels.Of(text, column));
        }
    }
}

[Collection(LocalDateStateCollection.Name)]
public class ChartFigureTests : IDisposable
{
    private readonly string _language = LocalDate.Language;

    public ChartFigureTests() => LocalDate.Language = "en";

    public void Dispose() => LocalDate.Language = _language;

    private static RenderFragment Drawing => b =>
    {
        b.OpenElement(0, "div");
        b.AddAttribute(1, "class", "bars");
        b.AddContent(2, "drawn");
        b.CloseElement();
    };

    private static readonly ChartTable Weeks = ChartTable.FromPoints(ChartColumn.Week, ChartColumn.Hours,
        [new("28/09", "2h", 2), new("05/10", "4h", 4)]);

    private static readonly IReadOnlyList<ChartPoint> WeekPoints = [new("28/09", "2h", 2), new("05/10", "4h", 4)];

    [Fact]
    public async Task It_renders_a_figure_with_a_caption_a_table_and_a_hidden_drawing()
    {
        await using var ctx = new BunitContext().AddChartText();

        var cut = ctx.RenderSettled<ChartFigure>(p => p
            .Add(c => c.Table, Weeks).Add(c => c.Points, WeekPoints).Add(c => c.Title, "Trend").AddChildContent(Drawing));

        var figure = cut.Find("figure");
        Assert.NotNull(figure.QuerySelector("figcaption"));
        Assert.NotNull(figure.QuerySelector("table"));
        Assert.Equal("Trend", figure.QuerySelector("table > caption")!.TextContent);
        // Caption and table are for assistive technology only; the drawing is hidden from it.
        Assert.Contains("chart-figure-text", figure.QuerySelector("figcaption")!.ClassName);
        Assert.Contains("chart-figure-text", figure.QuerySelector("table")!.ClassName);
        var visual = figure.QuerySelector(".chart-figure-visual")!;
        Assert.Equal("true", visual.GetAttribute("aria-hidden"));
        Assert.Equal("drawn", visual.QuerySelector(".bars")!.TextContent);
        // ...and neither of them sits inside the hidden part.
        Assert.Null(visual.QuerySelector("table, figcaption"));
    }

    [Fact]
    public async Task The_table_has_column_headers_a_row_header_and_one_row_per_record()
    {
        await using var ctx = new BunitContext().AddChartText();

        var cut = ctx.RenderSettled<ChartFigure>(p => p.Add(c => c.Table, Weeks).AddChildContent(Drawing));

        Assert.Equal(["ColumnWeek", "ColumnHours"], cut.FindAll("thead th[scope=col]").Select(h => h.TextContent));
        var rows = cut.FindAll("tbody tr");
        Assert.Equal(2, rows.Count);
        Assert.Equal("28/09", rows[0].QuerySelector("th[scope=row]")!.TextContent);
        Assert.Equal("2h", rows[0].QuerySelector("td")!.TextContent);
        Assert.Equal("4h", rows[1].QuerySelector("td")!.TextContent);
    }

    [Fact]
    public async Task The_caption_is_the_generated_summary_unless_the_card_passes_its_own()
    {
        await using var ctx = new BunitContext().AddChartText();

        var generated = ctx.RenderSettled<ChartFigure>(p => p.Add(c => c.Table, Weeks).Add(c => c.Points, WeekPoints).AddChildContent(Drawing));
        var own = ctx.RenderSettled<ChartFigure>(p => p
            .Add(c => c.Table, Weeks).Add(c => c.Points, WeekPoints).Add(c => c.Summary, "12h in total").AddChildContent(Drawing));

        // The text table is the key here (no browser), which is the template of the generated sentence.
        Assert.Equal("SummaryRange", generated.Find("figcaption").TextContent);
        Assert.Equal("12h in total", own.Find("figcaption").TextContent);
    }

    // Android (TalkBack): a second hidden text next to the hidden table makes it skip the cells, so there the
    // summary is part of the table's caption. iOS/desktop keep the separate figcaption (VoiceOver unchanged).
    private sealed class AndroidPlatform : IClientPlatform
    {
        public string Name => "android";
        public bool ChartSummaryInTableCaption => true;
    }

    private static readonly AndroidPlatform Android = new();

    [Fact]
    public async Task On_Android_the_summary_is_part_of_the_table_caption_and_there_is_no_figcaption()
    {
        await using var ctx = new BunitContext().AddChartText(Android);

        var cut = ctx.RenderSettled<ChartFigure>(p => p
            .Add(c => c.Table, Weeks).Add(c => c.Points, WeekPoints).Add(c => c.Title, "Trend").Add(c => c.Summary, "12h in total").AddChildContent(Drawing));

        var figure = cut.Find("figure");
        Assert.Empty(cut.FindAll("figcaption"));
        Assert.Equal("Trend. 12h in total", figure.QuerySelector("table > caption")!.TextContent);
        // exactly one hidden text element: the table
        Assert.Single(figure.QuerySelectorAll(".chart-figure-text"));
        Assert.Contains("chart-figure-text", figure.QuerySelector("table")!.ClassName);
    }

    [Theory]
    [InlineData("Trend", "12h in total", "Trend. 12h in total")]
    [InlineData("Trend.", "12h in total", "Trend. 12h in total")]
    [InlineData("趋势。", "共12小时", "趋势。 共12小时")]
    [InlineData(null, "12h in total", "12h in total")]
    [InlineData("Trend", "", "Trend")]
    public async Task On_Android_the_caption_joins_title_and_summary_without_stray_punctuation(string? title, string summary, string expected)
    {
        await using var ctx = new BunitContext().AddChartText(Android);

        var cut = ctx.RenderSettled<ChartFigure>(p => p
            .Add(c => c.Table, Weeks).Add(c => c.Title, title).Add(c => c.Summary, summary).AddChildContent(Drawing));

        // Without a summary of its own and without points there is no summary text at all.
        Assert.Equal(expected, cut.Find("table > caption").TextContent);
    }

    [Fact]
    public async Task On_Android_without_title_and_summary_the_table_has_no_caption()
    {
        await using var ctx = new BunitContext().AddChartText(Android);

        var cut = ctx.RenderSettled<ChartFigure>(p => p.Add(c => c.Table, Weeks).AddChildContent(Drawing));

        Assert.Empty(cut.FindAll("caption"));
        Assert.Empty(cut.FindAll("figcaption"));
    }

    [Fact]
    public async Task On_Android_a_chart_without_a_table_keeps_a_single_hidden_summary_figcaption()
    {
        await using var ctx = new BunitContext().AddChartText(Android);

        var cut = ctx.RenderSettled<ChartFigure>(p => p.Add(c => c.Summary, "12h in total").AddChildContent(Drawing));

        Assert.Equal("12h in total", cut.Find("figcaption.chart-figure-text").TextContent);
        Assert.Empty(cut.FindAll("table"));
    }

    // Apple (VoiceOver) and an unknown platform keep today's markup byte for byte.
    private sealed class ApplePlatform : IClientPlatform
    {
        public string Name => "ios";
    }

    [Fact]
    public async Task On_Apple_or_when_the_platform_is_unknown_the_markup_is_unchanged_for_VoiceOver()
    {
        foreach (var platform in new IClientPlatform[] { new ApplePlatform(), new BrowserClientPlatform() })
        {
            await using var ctx = new BunitContext().AddChartText(platform);

            var cut = ctx.RenderSettled<ChartFigure>(p => p
                .Add(c => c.Table, Weeks).Add(c => c.Title, "Trend").Add(c => c.Summary, "12h in total").AddChildContent(Drawing));

            Assert.Equal("12h in total", cut.Find("figcaption.chart-figure-text").TextContent);
            Assert.Equal("Trend", cut.Find("table > caption").TextContent);
        }
    }

    [Theory]
    // Android phone and tablet
    [InlineData("Mozilla/5.0 (Linux; Android 14; SM-X700) AppleWebKit/537.36 Chrome/126.0 Safari/537.36", true)]
    // Android tablet with Chrome's "Desktop site" on: a Linux desktop UA without "Android"
    [InlineData("Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/158.0.0.0 Safari/537.36", true)]
    // Windows Chrome, Firefox
    [InlineData("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36", true)]
    [InlineData("Mozilla/5.0 (X11; Ubuntu; Linux x86_64; rv:128.0) Gecko/20100101 Firefox/128.0", true)]
    // iPhone Safari, iPod, iPad (classic iPad UA and the Macintosh UA of iPadOS Safari)
    [InlineData("Mozilla/5.0 (iPhone; CPU iPhone OS 17_5 like Mac OS X) AppleWebKit/605.1.15 Mobile/15E148", false)]
    [InlineData("Mozilla/5.0 (iPod touch; CPU iPhone OS 15_0 like Mac OS X) AppleWebKit/605.1.15 Mobile/15E148", false)]
    [InlineData("Mozilla/5.0 (iPad; CPU OS 17_5 like Mac OS X) AppleWebKit/605.1.15 Mobile/15E148", false)]
    [InlineData("Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.5 Mobile/15E148 Safari/604.1", false)]
    // Mac Safari and Mac Chrome
    [InlineData("Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 Version/17.5 Safari/605.1.15", false)]
    [InlineData("Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36", false)]
    // unknown means the old markup
    [InlineData("", false)]
    [InlineData(null, false)]
    public void The_browser_platform_puts_the_summary_in_the_caption_on_every_user_agent_but_Apple(string? userAgent, bool expected)
    {
        Assert.Equal(expected, BrowserClientPlatform.UsesSummaryInCaption(userAgent));
        Assert.Equal(expected, new BrowserClientPlatform(new FakeUserAgentRuntime(userAgent)).ChartSummaryInTableCaption);
    }

    [Fact]
    public void The_browser_platform_without_a_runtime_or_with_a_failing_one_keeps_the_Apple_safe_markup()
    {
        Assert.False(new BrowserClientPlatform().ChartSummaryInTableCaption);
        Assert.False(new BrowserClientPlatform(new FakeUserAgentRuntime(null, throws: true)).ChartSummaryInTableCaption);
    }

    // Stands in for the in-process JS runtime that answers getUserAgent.
    private sealed class FakeUserAgentRuntime(string? userAgent, bool throws = false) : IJSInProcessRuntime
    {
        public TValue Invoke<TValue>(string identifier, params object?[]? args) =>
            throws ? throw new InvalidOperationException("no browser") : (TValue)(object)userAgent!;

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => throw new NotSupportedException();

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            throw new NotSupportedException();
    }

    [Fact]
    public async Task Without_points_or_summary_there_is_no_caption_and_without_rows_there_is_no_table()
    {
        await using var ctx = new BunitContext().AddChartText();

        var cut = ctx.RenderSettled<ChartFigure>(p => p.AddChildContent(Drawing));

        Assert.Empty(cut.FindAll("figcaption"));
        Assert.Empty(cut.FindAll("table"));
        Assert.Equal("drawn", cut.Find(".chart-figure-visual").TextContent);
    }

    [Fact]
    public async Task Nothing_in_the_figure_is_a_tab_stop()
    {
        await using var ctx = new BunitContext().AddChartText();

        var cut = ctx.RenderSettled<ChartFigure>(p => p.Add(c => c.Table, Weeks).Add(c => c.Points, WeekPoints).AddChildContent(Drawing));

        Assert.Empty(cut.FindAll("button, a[href], input, select, textarea, [tabindex]"));
    }

    [Fact]
    public async Task The_dashboard_trend_card_lists_every_week_with_its_hours_and_hides_the_bars()
    {
        await using var ctx = new BunitContext().AddChartText();
        var monday = new DateTime(2026, 9, 28);

        var cut = ctx.RenderSettled<DashboardTrendChart>(p => p
            .Add(c => c.Label, "Last weeks")
            .Add(c => c.Weeks, [new DashboardTrendChart.WeekTrend(monday, "28.09", 2.5, 100, true),
                                new DashboardTrendChart.WeekTrend(monday.AddDays(7), "05.10", 1, 40, false)]));

        var rows = cut.FindAll("figure tbody tr");
        Assert.Equal(2, rows.Count);
        Assert.Equal("2h 30m", rows[0].QuerySelector("td")!.TextContent);
        Assert.Equal("1h 0m", rows[1].QuerySelector("td")!.TextContent);
        Assert.Equal("Last weeks", cut.Find("figure table > caption").TextContent);
        Assert.NotNull(cut.Find(".chart-figure-visual[aria-hidden=true] .trend-chart"));
    }

    [Fact]
    public async Task The_monthly_breakdown_lists_one_row_per_course_and_month()
    {
        await using var ctx = new BunitContext().AddChartText();

        var cut = ctx.RenderSettled<StatsMonthlyBreakdownCard>(p => p
            .Add(c => c.Stacks,
            [
                new StatsMonthlyBreakdownCard.StackedMonth("Sep", [new("Algebra", "#6c8cff", 2, 50), new("Physics", "#e17055", 1, 25)], "3h 0m"),
                new StatsMonthlyBreakdownCard.StackedMonth("Oct", [new("Algebra", "#6c8cff", 4, 100)], "4h 0m"),
            ])
            .Add(c => c.Legend, [new("Algebra", "#6c8cff"), new("Physics", "#e17055")]));

        var rows = cut.FindAll("figure tbody tr").Select(r => string.Join("|", r.Children.Select(c => c.TextContent))).ToList();
        Assert.Equal(["Sep|Algebra|2h 0m", "Sep|Physics|1h 0m", "Oct|Algebra|4h 0m"], rows);
    }

    [Fact]
    public async Task A_second_series_gets_a_texture_in_the_bars_and_in_its_legend_swatch()
    {
        await using var ctx = new BunitContext().AddChartText();

        var cut = ctx.RenderSettled<StatsMonthlyBreakdownCard>(p => p
            .Add(c => c.Stacks, [new StatsMonthlyBreakdownCard.StackedMonth("Sep", [new("Algebra", "#6c8cff", 2, 50), new("Physics", "#e17055", 1, 25)], "3h 0m")])
            .Add(c => c.Legend, [new("Algebra", "#6c8cff"), new("Physics", "#e17055")]));

        var segments = cut.FindAll(".stacked-seg");
        Assert.DoesNotContain("series-pat", segments[0].ClassName);
        Assert.Contains("series-pat-1", segments[1].ClassName);
        var swatches = cut.FindAll(".donut-swatch");
        Assert.DoesNotContain("series-pat", swatches[0].ClassName);
        Assert.Contains("series-pat-1", swatches[1].ClassName);
    }

    [Fact]
    public async Task The_rhythm_card_says_the_peak_in_words_in_its_table()
    {
        await using var ctx = new BunitContext().AddChartText();

        var cut = ctx.RenderSettled<StatsRhythmCard>(p => p
            .Add(c => c.PeakLabel, "your peak")
            .Add(c => c.WeekdayHours, [new("Mon", 1, 25), new("Tue", 4, 100)])
            .Add(c => c.TimeOfDayHours, [new("00-06", 0, 0), new("06-12", 4, 100)]));

        var figures = cut.FindAll("figure");
        Assert.Equal(2, figures.Count);
        var weekdayRows = figures[0].QuerySelectorAll("tbody tr");
        Assert.Equal("1h 0m", weekdayRows[0].QuerySelector("td")!.TextContent);
        Assert.Equal("4h 0m · your peak", weekdayRows[1].QuerySelector("td")!.TextContent);
        Assert.Equal("ColumnWeekday", figures[0].QuerySelector("thead th")!.TextContent);
        Assert.Equal("ColumnTimeOfDay", figures[1].QuerySelector("thead th")!.TextContent);
    }

    [Fact]
    public async Task The_weekday_ranking_says_the_peak_in_words_next_to_its_star()
    {
        await using var ctx = new BunitContext().AddChartText();

        var cut = ctx.RenderSettled<StatsWeekdayRankingCard>(p => p
            .Add(c => c.PeakLabel, "your peak")
            .Add(c => c.WeekdayHours, [new("Mon", 1, 25), new("Tue", 4, 100)]));

        var top = cut.FindAll(".ranking-row")[0];
        Assert.Equal("true", top.QuerySelector(".ranking-peak-star")!.GetAttribute("aria-hidden"));
        Assert.Contains("your peak", top.QuerySelector(".ranking-label .visually-hidden")!.TextContent);
        Assert.Empty(cut.FindAll(".ranking-row")[1].QuerySelectorAll(".ranking-peak-star"));
    }

    [Fact]
    public async Task The_donut_ring_has_a_table_and_the_legend_rows_expose_their_selected_state()
    {
        await using var ctx = new BunitContext().AddChartText();
        var slices = new List<StatsCourseDonutCard.DonutSlice>
        {
            new("Algebra", "#6c8cff", 10, 80, 3, [], []),
            new("Physics", "#e17055", 2.5, 20, 1, [], []),
        };

        var cut = ctx.RenderSettled<StatsCourseDonutCard>(p => p.Add(c => c.Slices, slices).Add(c => c.SessionCountFormat, "{0}"));

        Assert.Equal(2, cut.FindAll("figure tbody tr").Count);
        Assert.Equal("true", cut.Find(".donut-chart").ParentElement!.GetAttribute("aria-hidden"));
        var rows = cut.FindAll(".donut-legend-row");
        Assert.All(rows, r => Assert.Equal("false", r.GetAttribute("aria-pressed")));

        rows[1].Click();

        rows = cut.FindAll(".donut-legend-row");
        Assert.Equal("false", rows[0].GetAttribute("aria-pressed"));
        Assert.Equal("true", rows[1].GetAttribute("aria-pressed"));
        rows[1].Click();
        Assert.All(cut.FindAll(".donut-legend-row"), r => Assert.Equal("false", r.GetAttribute("aria-pressed")));
    }
}
