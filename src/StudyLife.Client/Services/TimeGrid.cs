// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Globalization;

namespace StudyLife.Client.Services;

/// <summary>
/// The minute maths of the calendar's time grid. The grid has no pixel size in C#: everything is
/// placed in <b>minutes</b> (custom properties <c>--at</c>, <c>--len</c>, <c>--grid-minutes</c>) and
/// <c>calendar.css</c> turns a minute into a length with <c>--min-px</c>, a rem-based token
/// (<c>base.css</c>), so the grid grows with the text size and the browser's font size. The one place
/// that knows a minute's length is that token; the only thing that needs it back as a number is a
/// pointer position, which is measured from the rendered grid (<see cref="PxPerMinute"/>).
/// </summary>
public static class TimeGrid
{
    public const int MinutesPerHour = 60;

    public const int MinutesPerDay = 24 * MinutesPerHour;

    /// <summary>Custom properties placing something at <paramref name="minuteOfDay"/>.</summary>
    public static string At(int minuteOfDay) => $"--at:{minuteOfDay}";

    /// <summary>Custom properties placing something at <paramref name="startMinute"/> and spanning
    /// <paramref name="lengthMinutes"/>.</summary>
    public static string Span(int startMinute, double lengthMinutes) =>
        $"{At(startMinute)};--len:{lengthMinutes.ToString("0.##", CultureInfo.InvariantCulture)}";

    /// <summary>The grid's size, set once on the grid element and inherited by the day columns.</summary>
    public static string GridMinutes => $"--grid-minutes:{MinutesPerDay}";

    /// <summary>The minute of the day a wall-clock time falls on.</summary>
    public static int MinuteOfDay(DateTime time) => time.Hour * MinutesPerHour + time.Minute;

    /// <summary>Length of one minute in rendered pixels, from the rendered height of a day column.</summary>
    public static double PxPerMinute(double dayBodyHeightPx) => dayBodyHeightPx / MinutesPerDay;

    /// <summary>The hour (0 to 23) under a pointer <paramref name="offsetYPx"/> below the top of a day
    /// column. A pointer outside the day clamps to its first or last hour; an unmeasured grid
    /// (<paramref name="pxPerMinute"/> not positive) gives the first hour.</summary>
    public static int HourAt(double offsetYPx, double pxPerMinute)
    {
        if (!(pxPerMinute > 0)) return 0;
        var minute = offsetYPx / pxPerMinute;
        return Math.Clamp((int)Math.Floor(minute / MinutesPerHour), 0, 23);
    }
}
