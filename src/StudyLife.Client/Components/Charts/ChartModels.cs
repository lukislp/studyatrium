// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

namespace StudyLife.Client.Components.Charts;

/// <summary>
/// The column titles of a chart's data table (WCAG 1.1.1, 1.3.1). They are an enum, not strings, so
/// every card names its columns the same way and <see cref="ChartFigure"/> is the one place that
/// turns them into translated text (ChartText, all 27 languages).
/// </summary>
public enum ChartColumn
{
    Item,
    Value,
    Date,
    Week,
    Month,
    Weekday,
    TimeOfDay,
    Course,
    Courses,
    Hours,
    Sessions,
    Grade,
    Ects,
    Notes,
    Actual,
    Target,
}

/// <summary>One value of a chart as the summary needs it: what it is called, how it is written for
/// a person (already formatted and localised by the card) and the number it is ranked by.</summary>
public sealed record ChartPoint(string Label, string ValueLabel, double Value);

/// <summary>A cell of the time-of-day heatmap: a weekday (0 = Monday) and an hour (0-23).</summary>
public sealed record ChartSlot(int Weekday, int Hour);

/// <summary>One row of a chart's data table. The first cell is the row header (the week, the course,
/// the day); the others are the values, already formatted and localised.</summary>
public sealed record ChartRow(IReadOnlyList<string> Cells)
{
    public static ChartRow Of(params string[] cells) => new(cells);
}

/// <summary>
/// The text equivalent of a chart: the same records the bars are drawn from, as a table a screen
/// reader can walk through cell by cell. Built in plain C# by the cards (see the From... methods), so
/// the markup holds no logic and the rows are unit-tested.
/// </summary>
public sealed record ChartTable(IReadOnlyList<ChartColumn> Columns, IReadOnlyList<ChartRow> Rows)
{
    public static ChartTable Empty { get; } = new([], []);

    public bool IsEmpty => Rows.Count == 0;

    /// <summary>A two-column table: what the value belongs to, and the value.</summary>
    public static ChartTable FromPoints(ChartColumn labelColumn, ChartColumn valueColumn, IEnumerable<ChartPoint> points) =>
        new([labelColumn, valueColumn], points.Select(p => ChartRow.Of(p.Label, p.ValueLabel)).ToList());

    /// <summary>A table with any number of columns.</summary>
    public static ChartTable Of(IEnumerable<ChartColumn> columns, IEnumerable<ChartRow> rows) =>
        new(columns.ToList(), rows.ToList());
}
