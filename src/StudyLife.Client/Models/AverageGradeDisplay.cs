// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Client.Services;
using StudyLife.Shared.Grading;

namespace StudyLife.Client.Models;

/// <summary>
/// How a programme average is shown on every surface that has one (dashboard tile, statistics tile,
/// report, shared progress, programme comparison): in the programme's own scale first, and the German
/// equivalent as a secondary line only when the scheme is not German. A German programme shows exactly
/// the German grade, no extra line. The one place that decides this; the surfaces only lay it out.
/// Pure: the "German grade: {0}" text is passed in.
/// </summary>
public sealed record AverageGradeDisplay(string Primary, string? GermanLine)
{
    /// <summary>The average in its own scale for a programme not graded in German grades; null for a German one or no value (the German grade is then the one to show).</summary>
    public static string? NativeLabel(decimal? native, GradeScale scale) =>
        native is { } value && scale.Kind != GradeScaleKind.GermanGrade ? ChartGradeFormat.Average(value, scale) : null;

    /// <summary>
    /// <paramref name="germanLabel"/> is the German grade as the server writes it ("1,70", "–" or null when no course counts),
    /// <paramref name="native"/> the average in <paramref name="scale"/>, <paramref name="germanFormat"/> the secondary line's text ("German grade: {0}").
    /// </summary>
    public static AverageGradeDisplay Create(string? germanLabel, decimal? native, GradeScale scale, string? germanFormat)
    {
        var hasGerman = !string.IsNullOrEmpty(germanLabel) && germanLabel != "–";
        var german = hasGerman ? LocalNumber.Localize(germanLabel) ?? "–" : "–";
        if (NativeLabel(native, scale) is not { } nativeLabel) return new AverageGradeDisplay(german, null);
        var line = hasGerman && !string.IsNullOrEmpty(germanFormat) ? string.Format(germanFormat, german) : null;
        return new AverageGradeDisplay(nativeLabel, line);
    }
}
