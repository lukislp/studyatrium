// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Client.Components.Stats;
using StudyLife.Client.Models;
using StudyLife.Shared;
using StudyLife.Shared.Grading;

namespace StudyLife.Client.Pages;

public partial class Stats
{
    private List<StatsGradeChartCard.GradePoint> _gradePoints = new();
    // Semester number behind each _gradePoints entry's Label (T.SemesterShortFormat), parallel
    // list in the same order, so RefreshGradePointLabels can rebuild the labels on a live
    // language switch.
    private List<int> _gradePointSemesters = new();
    private List<StatsHoursGradeScatterCard.ScatterPoint> _scatterPoints = new();
    private string _scatterMaxHoursLabel = "0h";
    private List<StatsGradeDistributionCard.GradeBucket> _gradeDistribution = new();
    // The programme's own scale (the grade charts and the average tile are drawn in it) and how many
    // courses have only a provisional grade (left out of the three grade charts).
    private GradeScale _gradeScale = GradeScale.German;
    private int _gradeChartsProvisionalCount;
    // The grading texts (preset band names) and, parallel to _gradeDistribution, each bucket's band key and
    // free text, so the band names can be rebuilt when the language changes (they are baked from texts).
    private StudyLife.Client.I18nText.GradingText _gradingText = new();
    private List<(string? Key, string? Label)> _gradeBandSources = new();

    private string? GradeBandName(string? key, string? label) =>
        key is null && label is null ? null : GradingTexts.BandName(_gradingText, key ?? "", label);

    private void RefreshGradeBandNames()
    {
        if (_gradeDistribution.Count != _gradeBandSources.Count) return;
        _gradeDistribution = _gradeDistribution
            .Select((b, i) => b with { BandName = GradeBandName(_gradeBandSources[i].Key, _gradeBandSources[i].Label) })
            .ToList();
    }
    private List<StatsGradeTimelineCard.GradePoint> _gradeTimelinePoints = new();
    private List<StatsHoursEctsScatterCard.ScatterPoint> _hoursEctsPoints = new();
    private string _hoursEctsMaxHoursLabel = "0h";
    private string _hoursEctsMaxEctsLabel = "0";

    /// <summary>Grade distribution/history/timeline plus the two scatter charts. The per-semester
    /// grade history is the only one that needs T (its "S{0}" label, see
    /// RefreshGradePointLabels); the grade-band labels are fixed notation of the German scale and
    /// the scatter points carry catalog names, so both come ready-made from the builder.</summary>
    private void ApplyGrades(StatsCoreSummaryDto core)
    {
        _gradeScale = core.GradeScale;
        _gradeChartsProvisionalCount = core.GradeChartsProvisionalCount;
        _averageGradeIsProvisional = core.AverageGradeIsProvisional;
        _averageGradeNativeLabel = core.AverageGradeNative is { } native && _gradeScale.Kind != GradeScaleKind.GermanGrade ? ChartGradeFormat.Average(native, _gradeScale) : null;

        _gradeBandSources = core.GradeDistribution.Select(b => (b.BandLabelKey, b.BandLabel)).ToList();
        _gradeDistribution = core.GradeDistribution
            .Select(b => new StatsGradeDistributionCard.GradeBucket(b.Label, b.Count, b.Percent, GradeBandName(b.BandLabelKey, b.BandLabel)))
            .ToList();

        _gradePointSemesters = core.GradeHistory.Select(g => g.Semester).ToList();
        _gradePoints = core.GradeHistory
            .Select(g => new StatsGradeChartCard.GradePoint(
                string.Format(T.SemesterShortFormat ?? "", g.Semester), g.AvgGrade, g.CourseCount, g.BarPercent))
            .ToList();

        _gradeTimelinePoints = core.GradeTimeline
            .Select(p => new StatsGradeTimelineCard.GradePoint(p.Date, p.CourseName, p.Color, p.Grade, p.BarPercent, _gradeScale))
            .ToList();

        _scatterMaxHoursLabel = core.HoursGradeScatter.MaxHoursLabel;
        _scatterPoints = core.HoursGradeScatter.Points
            .Select(p => new StatsHoursGradeScatterCard.ScatterPoint(
                p.Name, p.Icon, p.Color, p.Hours, p.Grade, p.XPercent, p.YPercent, _gradeScale))
            .ToList();

        _hoursEctsMaxHoursLabel = core.HoursEctsScatter.MaxHoursLabel;
        _hoursEctsMaxEctsLabel = core.HoursEctsScatter.MaxEctsLabel;
        _hoursEctsPoints = core.HoursEctsScatter.Points
            .Select(p => new StatsHoursEctsScatterCard.ScatterPoint(
                p.Name, p.Icon, p.Color, p.Hours, p.EctsEarned, p.XPercent, p.YPercent))
            .ToList();
    }

    /// <summary>Rebuilds each _gradePoints entry's Label (T.SemesterShortFormat) from
    /// _gradePointSemesters + the CURRENT T, using the already-computed grade/count/percent -
    /// avoids re-running the builder on a live language switch.</summary>
    private void RefreshGradePointLabels()
    {
        if (_gradePoints.Count != _gradePointSemesters.Count) return;
        _gradePoints = _gradePoints
            .Select((p, i) => p with { Label = string.Format(T.SemesterShortFormat ?? "", _gradePointSemesters[i]) })
            .ToList();
    }
}
