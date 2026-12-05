// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

namespace StudyLife.Shared;

/// <summary>
/// The ONE definition of "where am I against my study target" for a window (week or month).
/// Every card, tile, widget and metrics endpoint reads its numbers from here instead of doing
/// its own arithmetic (owner decision 2026-11-29):
/// <list type="bullet">
///   <item>Progress is STUDIED time only (<see cref="StudyMetrics.IsStudied"/>). Planned sessions
///   never count toward it; they are reported separately as <see cref="PlannedHours"/>.</item>
///   <item>"Remaining" is measured up to the MINIMUM of the target range
///   (<see cref="RemainingToMinHours"/>). Reaching the minimum is on target; the range
///   min-max stays visible as the goal.</item>
///   <item>The "below target" WARNING is a separate question from "remaining" (owner decision
///   2026-11-30): it fires only when studied time is behind the pro-rata pace of the minimum,
///   measured over the days already COMPLETED in the window (<see cref="ExpectedToDateHours"/>,
///   <see cref="IsBehind"/>). Monday (or the 1st) has expected 0, so a user on schedule never sees
///   a warning at the start of a window. A window that is over keeps the plain rule.</item>
/// </list>
/// <see cref="UnscheduledToMinHours"/> is the one planning-only figure (what is still missing once
/// the planned sessions are also taken into account): it exists so the week plan generator does not
/// book hours that are already in the calendar, and is never shown as progress.
/// </summary>
public readonly record struct TargetStatus(
    double StudiedHours, double PlannedHours, double MinHours, double MaxHours, double? PaceMinHours = null)
{
    /// <summary>
    /// What should be studied by now: the minimum times the completed days of the window over its
    /// length (computed by <see cref="StudyMetrics.CalcTargetStatus"/>). Without pace information
    /// (a status built without a window) the whole minimum is expected, the plain rule.
    /// </summary>
    public double ExpectedToDateHours => PaceMinHours ?? MinHours;

    /// <summary>
    /// The "below target" warning: studied time is behind the pace of the minimum. Always implies
    /// that the minimum is not reached yet (<see cref="OnTarget"/> is false), never the reverse.
    /// </summary>
    public bool IsBehind => HasTarget && StudiedHours < ExpectedToDateHours;

    /// <summary>False when no goal is configured (max 0): nothing to measure against, so no warning.</summary>
    public bool HasTarget => MaxHours > 0;

    /// <summary>Hours still to study to reach the minimum; 0 once reached or without a target.</summary>
    public double RemainingToMinHours => HasTarget ? Math.Max(0, MinHours - StudiedHours) : 0;

    /// <summary>The minimum is reached (or there is no target to miss).</summary>
    public bool OnTarget => !HasTarget || StudiedHours >= MinHours;

    /// <summary>The top of the range is reached.</summary>
    public bool ReachedMax => HasTarget && StudiedHours >= MaxHours;

    /// <summary>
    /// Hours still missing to the minimum after counting planned sessions as well. Planning aid
    /// only (week plan generator); never a progress figure.
    /// </summary>
    public double UnscheduledToMinHours => HasTarget ? Math.Max(0, MinHours - StudiedHours - PlannedHours) : 0;
}

public static partial class StudyMetrics
{
    /// <summary>
    /// Builds the <see cref="TargetStatus"/> of a window: sessions starting on a day in
    /// [<paramref name="fromInclusive"/>, <paramref name="toExclusive"/>) split into studied
    /// (<see cref="IsStudied"/>) and planned (everything else). Pass <see cref="DateTime.MaxValue"/>
    /// for an open upper bound; the window is then the calendar month of
    /// <paramref name="fromInclusive"/> for the pace. The week and month windows of the app use
    /// <see cref="CalcWeekTargetStatus"/>/<see cref="CalcMonthTargetStatus"/>, both bounded.
    /// </summary>
    public static TargetStatus CalcTargetStatus(
        IEnumerable<StudySessionDto> sessions, DateTime fromInclusive, DateTime toExclusive,
        DateTime now, double minHours, double maxHours)
    {
        double studied = 0, planned = 0;
        foreach (var s in sessions)
        {
            var day = s.StartTime.Date;
            if (day < fromInclusive || day >= toExclusive) continue;
            var hours = (s.EndTime - s.StartTime).TotalHours;
            if (IsStudied(s, now)) studied += hours; else planned += hours;
        }
        return new TargetStatus(studied, planned, minHours, maxHours,
            CalcPaceMinHours(fromInclusive, toExclusive, now, minHours));
    }

    /// <summary>
    /// The <see cref="TargetStatus"/> of the Monday-Sunday week containing <paramref name="today"/>:
    /// [<see cref="WeekStartOf"/>, +7 days). The one week window used by the dashboard, the
    /// metrics API and the weekly nudge.
    /// </summary>
    public static TargetStatus CalcWeekTargetStatus(
        IEnumerable<StudySessionDto> sessions, DateTime today, DateTime now, double minHours, double maxHours)
    {
        var weekStart = WeekStartOf(today);
        return CalcTargetStatus(sessions, weekStart, weekStart.AddDays(7), now, minHours, maxHours);
    }

    /// <summary>
    /// The <see cref="TargetStatus"/> of the calendar month containing <paramref name="today"/>:
    /// [1st, 1st of the next month). Bounded on both ends, so an explicit past `now` (the metrics
    /// API's "last month in full" query) covers exactly that month and a session of a later month
    /// (planned, or timer-completed) is never counted in it. Same pace as before: the window is
    /// the month's real day count.
    /// </summary>
    public static TargetStatus CalcMonthTargetStatus(
        IEnumerable<StudySessionDto> sessions, DateTime today, DateTime now, double minHours, double maxHours)
    {
        var monthStart = new DateTime(today.Year, today.Month, 1);
        return CalcTargetStatus(sessions, monthStart, monthStart.AddMonths(1), now, minHours, maxHours);
    }

    /// <summary>
    /// Studied hours of one calendar day: sessions STARTING on <paramref name="day"/> for which
    /// <see cref="IsStudied"/> holds, each with its full scheduled length - the one-day window of
    /// <see cref="CalcTargetStatus"/>, so "today" follows exactly the same rules as the week and
    /// month figures. Used by the dashboard's today ring and the metrics API's Hours.Today; scope
    /// <paramref name="sessions"/> to the active programme before calling.
    /// </summary>
    public static double CalcStudiedHoursOnDay(IEnumerable<StudySessionDto> sessions, DateTime day, DateTime now) =>
        CalcTargetStatus(sessions, day.Date, day.Date.AddDays(1), now, 0, 0).StudiedHours;

    /// <summary>
    /// Pro-rata pace of the minimum: minimum x completed days before today / days in the window.
    /// Monday (or the 1st) is 0, a window that has not started yet is 0, a window that is over is
    /// the whole minimum (plain rule). An open upper bound means the calendar month of
    /// <paramref name="fromInclusive"/> (its real day count).
    /// </summary>
    internal static double CalcPaceMinHours(DateTime fromInclusive, DateTime toExclusive, DateTime now, double minHours)
    {
        var windowDays = toExclusive == DateTime.MaxValue
            ? DateTime.DaysInMonth(fromInclusive.Year, fromInclusive.Month)
            : (int)(toExclusive.Date - fromInclusive.Date).TotalDays;
        if (windowDays <= 0) return minHours;
        var completedDays = Math.Clamp((int)(now.Date - fromInclusive.Date).TotalDays, 0, windowDays);
        return minHours * completedDays / windowDays;
    }

    /// <summary>
    /// Quota bar/warning of a <see cref="TargetStatus"/>: the bar is computed from STUDIED hours,
    /// the warning is the pace rule (<see cref="TargetStatus.IsBehind"/>), and MissingHours stays
    /// the plain distance to the minimum.
    /// </summary>
    public static QuotaResult CalcQuota(TargetStatus status)
    {
        var quota = CalcQuota(status.StudiedHours, status.MinHours, status.MaxHours);
        return quota with { Warning = status.IsBehind, MissingHours = status.RemainingToMinHours };
    }
}
