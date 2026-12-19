// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Shared.Grading;

namespace StudyLife.Shared.Tests;

/// <summary>
/// The grade distribution, the grade timeline and the hours-vs-grade scatter in the programme's own
/// scale: bands and ranges of a percentage / points scale, the axis direction (the best grade is
/// always the tallest bar / the top dot, whatever the direction of the scale), the provisional rule
/// (an unfinished grade is not plotted, like it is not in the average) and the German scale
/// unchanged (<see cref="StatsSummaryBuilderTests"/> keeps its fixture numbers as the oracle).
/// </summary>
public class StatsGradeChartsNativeScaleTests
{
    private static readonly DateTime Now = new(2026, 9, 4, 14, 30, 0);

    private static CourseDto Course(int id, int ects = 5) =>
        new() { Id = id, Semester = 1, Name = $"K{id}", Code = $"K{id}", Color = $"#00000{id}", Icon = "*", Ects = ects };

    private static CourseGoalDto Goal(int courseId, decimal? grade, DateTime? completedAt = null) =>
        new() { CourseId = courseId, CourseName = $"K{courseId}", Grade = grade, CompletedAt = completedAt };

    private static GradingScheme Percentage(params ClassificationBand[] bands) => new(
        GradeScale.Percentage, 40m, GradeRounding.None, PassRule.AverageOnly, GradeAggregation.CreditWeighted, bands);

    private static GradingScheme Points(bool higherIsBetter, decimal min, decimal max, decimal pass) => new(
        GradeScale.Points(min, max, higherIsBetter), pass, GradeRounding.None, PassRule.AverageOnly, GradeAggregation.CreditWeighted, []);

    private static GradingContext Context(GradingScheme scheme, params (int CourseId, AssessmentInput[] Items)[] courses) =>
        new(scheme, courses.ToDictionary(c => c.CourseId, c => new CourseGradingData(null, null, c.Items, [])));

    private static StatsCoreSummaryDto Core(GradingContext? grading, List<CourseDto> courses, List<CourseGoalDto> goals) =>
        StatsSummaryBuilder.BuildCore(new StatsSummaryInput
        {
            Settings = new UserSettingsDto { SelectedCourseIds = courses.Select(c => c.Id).ToList() },
            AllCourses = courses,
            Goals = goals,
            Grading = grading,
            Now = Now,
        });

    private static readonly ClassificationBand[] UkBands =
    [
        new(70m, "first"), new(60m, "upper_second"), ClassificationBand.User(50m, "Lower second"), new(40m, "third"),
    ];

    // ── Percentage scale ─────────────────────────────────────────────────────

    [Fact]
    public void Percentage_distribution_is_one_bucket_per_band_best_first_plus_below_the_lowest()
    {
        var courses = new List<CourseDto> { Course(1), Course(2), Course(3), Course(4), Course(5) };
        var goals = new List<CourseGoalDto> { Goal(1, 82m), Goal(2, 71m), Goal(3, 55m), Goal(4, 30m) };

        var buckets = Core(new GradingContext(Percentage(UkBands), new Dictionary<int, CourseGradingData>()), courses, goals).GradeDistribution;

        Assert.Equal(new[] { 2, 0, 1, 0, 1 }, buckets.Select(b => b.Count));
        Assert.Equal(new[] { "first", "upper_second", "", "third", null }, buckets.Select(b => b.BandLabelKey));
        Assert.Equal("Lower second", buckets[2].BandLabel);
        Assert.Equal(new[] { "≥ 70", "≥ 60", "≥ 50", "≥ 40", "< 40" }, buckets.Select(b => b.Label));
        Assert.Equal(new[] { 100.0, 0, 50, 0, 50 }, buckets.Select(b => b.Percent));
    }

    [Fact]
    public void Percentage_without_bands_is_ten_ranges_of_ten_best_first()
    {
        var courses = new List<CourseDto> { Course(1), Course(2), Course(3) };
        var goals = new List<CourseGoalDto> { Goal(1, 100m), Goal(2, 95m), Goal(3, 4m) };

        var buckets = Core(new GradingContext(Percentage(), new Dictionary<int, CourseGradingData>()), courses, goals).GradeDistribution;

        Assert.Equal(10, buckets.Count);
        Assert.Equal("90–100", buckets[0].Label);
        Assert.Equal("0–10", buckets[9].Label);
        Assert.Equal(2, buckets[0].Count);
        Assert.Equal(1, buckets[9].Count);
        Assert.All(buckets, b => Assert.Null(b.BandLabelKey));
    }

    [Fact]
    public void Percentage_timeline_and_scatter_put_the_best_grade_on_top()
    {
        var courses = new List<CourseDto> { Course(1), Course(2) };
        var goals = new List<CourseGoalDto>
        {
            Goal(1, 90m, new DateTime(2026, 7, 1)),
            Goal(2, 50m, new DateTime(2026, 8, 1)),
        };

        var core = Core(new GradingContext(Percentage(), new Dictionary<int, CourseGradingData>()), courses, goals);

        Assert.Equal(new[] { 90m, 50m }, core.GradeTimeline.Select(p => p.Grade));
        Assert.Equal(new[] { 90.0, 50.0 }, core.GradeTimeline.Select(p => p.BarPercent));
        // 5 + position * 90: 90 % -> 86, 50 % -> 50.
        Assert.Equal(new[] { 86.0, 50.0 }, core.HoursGradeScatter.Points.Select(p => Math.Round(p.YPercent, 6)));
        Assert.Equal(GradeScaleKind.Percentage, core.GradeScale.Kind);
    }

    // ── Points scales ────────────────────────────────────────────────────────

    [Fact]
    public void Points_higher_is_better_uses_round_ranges_with_the_best_range_first()
    {
        var courses = new List<CourseDto> { Course(1), Course(2) };
        var goals = new List<CourseGoalDto> { Goal(1, 15m), Goal(2, 9m) };

        var core = Core(new GradingContext(Points(true, 0m, 15m, 5m), new Dictionary<int, CourseGradingData>()), courses, goals);

        var labels = core.GradeDistribution.Select(b => b.Label).ToList();
        Assert.Equal("14–15", labels[0]);
        Assert.Equal("0–2", labels[^1]);
        Assert.Equal(8, labels.Count);
        Assert.Equal(1, core.GradeDistribution[0].Count);   // 15 sits in the best range (it holds the best value)
        Assert.Equal(1, core.GradeDistribution.Single(b => b.Label == "8–10").Count);
        // 15 is the top of the axis, 0 the bottom.
        Assert.Equal(new[] { 95.0, 59.0 }, core.HoursGradeScatter.Points.Select(p => Math.Round(p.YPercent, 6)));
    }

    [Fact]
    public void Points_lower_is_better_is_not_drawn_inverted()
    {
        // 1 is the best, 6 the worst (a Swiss-like scale with the best at the low end).
        var courses = new List<CourseDto> { Course(1), Course(2) };
        var goals = new List<CourseGoalDto>
        {
            Goal(1, 1m, new DateTime(2026, 7, 1)),
            Goal(2, 6m, new DateTime(2026, 8, 1)),
        };

        var core = Core(new GradingContext(Points(false, 1m, 6m, 4m), new Dictionary<int, CourseGradingData>()), courses, goals);

        Assert.Equal(new[] { 100.0, 0.0 }, core.GradeTimeline.Select(p => p.BarPercent));
        Assert.Equal(new[] { 95.0, 5.0 }, core.HoursGradeScatter.Points.Select(p => Math.Round(p.YPercent, 6)));
        Assert.StartsWith("1", core.GradeDistribution[0].Label);
    }

    // ── Provisional courses ──────────────────────────────────────────────────

    [Fact]
    public void A_provisional_course_is_left_out_of_all_three_charts_and_counted()
    {
        var courses = new List<CourseDto> { Course(1), Course(2) };
        // Course 1: final grade. Course 2: only half of its assessment weight graded -> provisional.
        var goals = new List<CourseGoalDto> { Goal(1, 80m, new DateTime(2026, 7, 1)), Goal(2, null, new DateTime(2026, 8, 1)) };
        var context = Context(Percentage(), (2, [new AssessmentInput(50m, 90m), new AssessmentInput(50m, null)]));

        var core = Core(context, courses, goals);

        Assert.Equal(1, core.GradeChartsProvisionalCount);
        Assert.Equal(1, core.GradeDistribution.Sum(b => b.Count));
        Assert.Equal(new[] { "K1" }, core.GradeTimeline.Select(p => p.CourseName));
        Assert.Equal(new[] { "K1" }, core.HoursGradeScatter.Points.Select(p => p.Name));
        // The average ignores it too (the rule the charts follow).
        Assert.Equal(80m, core.AverageGradeNative);
        var row = ProgrammeGrades.Calculate(goals, courses, context).GradeOf(2);
        Assert.True(row.IsProvisional);
    }

    [Fact]
    public void A_course_graded_through_complete_assessments_is_plotted_like_a_manual_grade()
    {
        var courses = new List<CourseDto> { Course(1), Course(2) };
        // Course 2 has no goal grade, but complete assessments: 75 average; the goal only carries the completion date.
        var goals = new List<CourseGoalDto> { Goal(1, 60m, new DateTime(2026, 7, 1)), Goal(2, null, new DateTime(2026, 8, 1)) };
        var context = Context(Percentage(), (2, [new AssessmentInput(60m, 70m), new AssessmentInput(40m, 82.5m)]));

        var core = Core(context, courses, goals);

        Assert.Equal(0, core.GradeChartsProvisionalCount);
        Assert.Equal(new[] { 60m, 75m }, core.GradeTimeline.Select(p => p.Grade));
        Assert.Equal(2, core.GradeDistribution.Sum(b => b.Count));
        Assert.Equal(2, core.HoursGradeScatter.Points.Count);
    }

    [Fact]
    public void A_manual_grade_wins_over_assessments_in_the_charts()
    {
        var courses = new List<CourseDto> { Course(1) };
        var goals = new List<CourseGoalDto> { Goal(1, 55m, new DateTime(2026, 7, 1)) };
        var context = Context(Percentage(), (1, [new AssessmentInput(100m, 95m)]));

        var core = Core(context, courses, goals);

        Assert.Equal(55m, Assert.Single(core.GradeTimeline).Grade);
    }

    // ── German scale ─────────────────────────────────────────────────────────

    [Fact]
    public void German_scale_keeps_its_half_grade_buckets_and_picks_up_derived_grades()
    {
        var courses = new List<CourseDto> { Course(1), Course(2) };
        var goals = new List<CourseGoalDto> { Goal(1, 1.7m, new DateTime(2026, 7, 1)) };
        // Course 2: complete assessments on the German scale, average 2.0.
        var context = Context(GradingPresets.Germany, (2, [new AssessmentInput(50m, 1.0m), new AssessmentInput(50m, 3.0m)]));

        var core = Core(context, courses, goals);

        Assert.Equal(new[] { "1,0–1,5", "1,6–2,0", "2,1–2,5", "2,6–3,0", "3,1–3,5", "3,6–4,0", "> 4,0" }, core.GradeDistribution.Select(b => b.Label));
        Assert.Equal(new[] { 0, 2, 0, 0, 0, 0, 0 }, core.GradeDistribution.Select(b => b.Count));
        Assert.Equal(2, core.HoursGradeScatter.Points.Count);
    }

    [Theory]
    [InlineData("1.0")]
    [InlineData("1.7")]
    [InlineData("2.3")]
    [InlineData("3.0")]
    [InlineData("4.0")]
    [InlineData("5.0")]
    [InlineData("5.5")]
    public void German_scale_axis_numbers_are_exactly_the_former_formulas(string text)
    {
        var grade = decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture);

        Assert.Equal(Math.Clamp((5.0 - (double)grade) / 4.0 * 100, 0, 100), GradeChartMath.BarPercent(GradeScale.German, grade));
        Assert.Equal(5 + Math.Clamp((5.0 - (double)grade) / 4.0, 0, 1) * 90, GradeChartMath.MarginPercent(GradeScale.German, grade));
    }

    [Fact]
    public void Pass_fail_has_no_distribution()
    {
        var scheme = GradingPresets.Germany with { Scale = GradeScale.PassFail, PassMark = 1m };

        Assert.Empty(GradeChartMath.Distribution(scheme, [1m, 0m]));
    }
}
