// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using Bunit;
using StudyLife.Client.Components.Stats;
using StudyLife.Client.Models;
using StudyLife.Client.Services;
using StudyLife.Shared.Grading;

namespace StudyLife.Client.Tests;

/// <summary>
/// The grade charts and tiles in the programme's own scale: how a grade is written by scale, the band
/// names under the distribution bars, the axis labels of the scatter (best on top, in the scale), the
/// provisional note and the average tile with the German grade as the secondary line. The German scale
/// must render as it always did.
/// </summary>
[Collection(LocalDateStateCollection.Name)]
public class NativeScaleGradeChartsTests : IDisposable
{
    private readonly string _language = LocalDate.Language;

    public NativeScaleGradeChartsTests() => LocalDate.Language = "en";

    public void Dispose() => LocalDate.Language = _language;

    [Fact]
    public void A_grade_is_written_by_its_scale()
    {
        Assert.Equal("1.7", ChartGradeFormat.Label(1.7m, GradeScale.German));
        Assert.Equal("1.3", ChartGradeFormat.Label(1.33m, null));
        Assert.Equal("67.5", ChartGradeFormat.Label(67.5m, GradeScale.Percentage));
        Assert.Equal("12", ChartGradeFormat.Label(12m, GradeScale.Points(0m, 15m, true)));
        Assert.Equal("2.00", ChartGradeFormat.Average(2m, GradeScale.German));
        Assert.Equal("68.25", ChartGradeFormat.Average(68.25m, GradeScale.Percentage));
    }

    [Fact]
    public void A_band_name_is_the_free_text_or_the_preset_key()
    {
        var t = GradingTextsTests.Texts("en");
        Assert.Equal("Lower second", GradingTexts.BandName(t, "", "Lower second"));
        Assert.Equal("First", GradingTexts.BandName(t, "first", null));
        Assert.Equal("Upper second (2:1)", GradingTexts.BandName(t, "upper_second", null));
        Assert.Equal("some_other_key", GradingTexts.BandName(t, "some_other_key", null));
        Assert.Equal("Obere zweite Klasse (2:1)", GradingTexts.BandName(GradingTextsTests.Texts("de"), "upper_second", null));
    }

    [Fact]
    public async Task The_distribution_shows_band_names_under_the_bars_and_the_threshold_in_the_tooltip()
    {
        await using var ctx = new BunitContext().AddChartText();

        var cut = ctx.Render<StatsGradeDistributionCard>(p => p
            .Add(c => c.Label, "Grade distribution")
            .Add(c => c.CountFormat, "{0} courses")
            .Add(c => c.Buckets, new List<StatsGradeDistributionCard.GradeBucket>
            {
                new("≥ 70", 2, 100, "First"),
                new("≥ 40", 1, 50, "Pass"),
                new("< 40", 0, 0),
            }));

        var labels = cut.FindAll(".mini-bar-label").Select(e => e.TextContent.Trim()).ToList();
        Assert.Equal(new[] { "First", "Pass", "< 40" }, labels);
        Assert.Contains(cut.FindAll(".mini-bar-col"), e => e.GetAttribute("title")!.StartsWith("First (≥ 70):"));
    }

    [Fact]
    public async Task The_german_distribution_renders_as_before_with_its_localized_ranges()
    {
        await using var ctx = new BunitContext().AddChartText();

        var cut = ctx.Render<StatsGradeDistributionCard>(p => p
            .Add(c => c.Label, "Grade distribution")
            .Add(c => c.CountFormat, "{0} courses")
            .Add(c => c.Buckets, new List<StatsGradeDistributionCard.GradeBucket> { new("1,0–1,5", 1, 100), new("> 4,0", 0, 0) }));

        Assert.Equal(new[] { "1.0–1.5", "> 4.0" }, cut.FindAll(".mini-bar-label").Select(e => e.TextContent.Trim()));
    }

    [Fact]
    public async Task The_scatter_axis_runs_from_the_best_to_the_worst_value_of_the_scale()
    {
        await using var ctx = new BunitContext().AddChartText();

        RenderScatter(ctx, GradeScale.Percentage, out var percentage);
        RenderScatter(ctx, GradeScale.German, out var german);

        Assert.Equal(new[] { "100", "0" }, percentage.FindAll(".scatter-y-axis span").Select(e => e.TextContent.Trim()));
        Assert.Equal(new[] { "1.0", "5.0" }, german.FindAll(".scatter-y-axis span").Select(e => e.TextContent.Trim()));
    }

    private static void RenderScatter(BunitContext ctx, GradeScale scale, out IRenderedComponent<StatsHoursGradeScatterCard> cut) =>
        cut = ctx.Render<StatsHoursGradeScatterCard>(p => p
            .Add(c => c.Label, "Hours vs. grade")
            .Add(c => c.GradeFormat, "Grade {0}")
            .Add(c => c.MaxHoursLabel, "10h")
            .Add(c => c.Scale, scale)
            .Add(c => c.Points, new List<StatsHoursGradeScatterCard.ScatterPoint> { new("A", "*", "#123456", 4, 75m, 50, 80, scale) }));

    [Fact]
    public async Task The_timeline_writes_each_grade_in_the_scale_of_the_programme()
    {
        await using var ctx = new BunitContext().AddChartText();

        var cut = ctx.Render<StatsGradeTimelineCard>(p => p
            .Add(c => c.Label, "Grades over time")
            .Add(c => c.GradeFormat, "Grade {0}")
            .Add(c => c.Points, new List<StatsGradeTimelineCard.GradePoint>
            {
                new(new DateTime(2026, 7, 1), "A", "#111111", 82.5m, 82.5, GradeScale.Percentage),
                new(new DateTime(2026, 8, 1), "B", "#222222", 50m, 50, GradeScale.Percentage),
            }));

        Assert.Equal(new[] { "82.5", "50" }, cut.FindAll(".mini-bar-value").Select(e => e.TextContent.Trim()));
    }

    [Fact]
    public void The_provisional_note_names_the_count_and_is_silent_for_none()
    {
        using var ctx = new BunitContext();

        var some = ctx.Render<StatsGradeProvisionalNote>(p => p.Add(c => c.Count, 2).Add(c => c.Format, "Not shown: {0}"));
        var none = ctx.Render<StatsGradeProvisionalNote>(p => p.Add(c => c.Count, 0).Add(c => c.Format, "Not shown: {0}"));

        Assert.Equal("Not shown: 2", some.Find(".chart-note").TextContent.Trim());
        Assert.Empty(none.FindAll(".chart-note"));
    }

    [Fact]
    public void The_average_tile_shows_the_native_average_with_the_german_grade_as_secondary()
    {
        using var ctx = new BunitContext();

        var cut = ctx.Render<StatsSummaryCard>(p => p
            .Add(c => c.AverageGradeLabel, "2,30")
            .Add(c => c.AvgGradeLabel, "Avg. grade")
            .Add(c => c.AverageGradeNativeLabel, "68.5")
            .Add(c => c.GermanGradeFormat, "German grade: {0}"));

        Assert.Contains("68.5", cut.Markup);
        Assert.Contains("German grade: 2.30", cut.Markup);
    }

    [Fact]
    public void A_preview_average_shows_its_note_on_the_stats_tile_and_a_real_one_does_not()
    {
        using var ctx = new BunitContext();

        var preview = ctx.Render<StatsSummaryCard>(p => p
            .Add(c => c.AverageGradeLabel, "2,30").Add(c => c.AvgGradeLabel, "Avg. grade")
            .Add(c => c.AverageGradeIsProvisional, true).Add(c => c.ProvisionalNote, "Preview only"));
        var real = ctx.Render<StatsSummaryCard>(p => p
            .Add(c => c.AverageGradeLabel, "2,30").Add(c => c.AvgGradeLabel, "Avg. grade")
            .Add(c => c.ProvisionalNote, "Preview only"));

        Assert.Contains("Preview only", preview.Markup);
        Assert.DoesNotContain("Preview only", real.Markup);
    }

    [Fact]
    public void A_preview_average_shows_its_note_on_the_dashboard_card_and_a_real_one_does_not()
    {
        using var ctx = new BunitContext();

        var preview = ctx.Render<StudyLife.Client.Components.Dashboard.DashboardProgressCard>(p => p
            .Add(c => c.AverageGradeLabel, "63").Add(c => c.AverageGradeIsProvisional, true).Add(c => c.ProvisionalNote, "Preview only"));
        var real = ctx.Render<StudyLife.Client.Components.Dashboard.DashboardProgressCard>(p => p
            .Add(c => c.AverageGradeLabel, "63").Add(c => c.ProvisionalNote, "Preview only"));

        Assert.Contains("Preview only", preview.Markup);
        Assert.DoesNotContain("Preview only", real.Markup);
    }

    [Fact]
    public void A_preview_programme_average_shows_its_note_in_the_programme_comparison()
    {
        using var ctx = new BunitContext();
        StatsProgramComparisonCard.ProgramRow Row(bool preview) =>
            new("UK", true, false, 1.0, 1, 10, 120, "2,30", 100, preview);

        var cut = ctx.Render<StatsProgramComparisonCard>(p => p
            .Add(c => c.GradeFormat, "Grade: {0}").Add(c => c.ProvisionalNote, "Preview only")
            .Add(c => c.Rows, [Row(true)]));
        var real = ctx.Render<StatsProgramComparisonCard>(p => p
            .Add(c => c.GradeFormat, "Grade: {0}").Add(c => c.ProvisionalNote, "Preview only")
            .Add(c => c.Rows, [Row(false)]));

        Assert.Contains("Preview only", cut.Markup);
        Assert.DoesNotContain("Preview only", real.Markup);
    }

    [Fact]
    public void The_average_tile_for_the_german_scale_is_unchanged()
    {
        using var ctx = new BunitContext();

        var cut = ctx.Render<StatsSummaryCard>(p => p
            .Add(c => c.AverageGradeLabel, "1,66")
            .Add(c => c.AvgGradeLabel, "Avg. grade")
            .Add(c => c.GermanGradeFormat, "German grade: {0}"));

        Assert.Contains("1.66", cut.Markup);
        Assert.DoesNotContain("German grade", cut.Markup);
    }
}
