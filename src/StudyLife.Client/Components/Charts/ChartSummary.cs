// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Globalization;

namespace StudyLife.Client.Components.Charts;

/// <summary>
/// The spoken summary of a chart (the figure's caption, WCAG 1.1.1): how many values it shows and
/// where the highest and the lowest are, so a screen reader user gets the shape of the chart in one
/// sentence and can open the table for the rest. Pure C#: the card passes its points, the translated
/// sentence comes from ChartText.
/// </summary>
public static class ChartSummary
{
    /// <summary>
    /// Fills the template: {0} number of values, {1} label of the highest, {2} its value, {3} label of the
    /// lowest, {4} its value. A tie keeps the first value in chart order. Empty when there is nothing to
    /// describe or the template is not loaded yet (the text table arrives after the first render).
    /// </summary>
    public static string Describe(string? template, IReadOnlyList<ChartPoint> points)
    {
        if (points.Count == 0 || string.IsNullOrEmpty(template)) return "";
        var highest = points[0];
        var lowest = points[0];
        foreach (var point in points)
        {
            if (point.Value > highest.Value) highest = point;
            if (point.Value < lowest.Value) lowest = point;
        }
        return string.Format(CultureInfo.InvariantCulture, template, points.Count,
            highest.Label, highest.ValueLabel, lowest.Label, lowest.ValueLabel);
    }
}

/// <summary>
/// Texture for chart series, so two series (or two courses) that have the same lightness in grayscale
/// still differ (WCAG 1.4.1). The first series stays plain, so a chart with one series looks as before;
/// the others get a light stripe or dot overlay (.series-pat-N in stats.css) that works on any colour.
/// </summary>
public static class ChartPatterns
{
    /// <summary>How many different textures there are; the seventh series starts again with the plain one.</summary>
    public const int Count = 6;

    /// <summary>The CSS class of the series at <paramref name="index"/> (empty for the plain one).</summary>
    public static string ClassFor(int index)
    {
        var slot = ((index % Count) + Count) % Count;
        return slot == 0 ? "" : $"series-pat-{slot}";
    }
}
