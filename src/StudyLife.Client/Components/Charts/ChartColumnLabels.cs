// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Client.I18nText;

namespace StudyLife.Client.Components.Charts;

/// <summary>The one mapping from a <see cref="ChartColumn"/> to its translated title.</summary>
public static class ChartColumnLabels
{
    public static string Of(ChartText text, ChartColumn column) => column switch
    {
        ChartColumn.Value => text.ColumnValue,
        ChartColumn.Date => text.ColumnDate,
        ChartColumn.Week => text.ColumnWeek,
        ChartColumn.Month => text.ColumnMonth,
        ChartColumn.Weekday => text.ColumnWeekday,
        ChartColumn.TimeOfDay => text.ColumnTimeOfDay,
        ChartColumn.Course => text.ColumnCourse,
        ChartColumn.Courses => text.ColumnCourses,
        ChartColumn.Hours => text.ColumnHours,
        ChartColumn.Sessions => text.ColumnSessions,
        ChartColumn.Grade => text.ColumnGrade,
        ChartColumn.Ects => text.ColumnEcts,
        ChartColumn.Notes => text.ColumnNotes,
        ChartColumn.Actual => text.ColumnActual,
        ChartColumn.Target => text.ColumnTarget,
        _ => text.ColumnItem,
    };
}
