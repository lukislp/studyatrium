// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Client.Services;
using StudyLife.Shared.Grading;

namespace StudyLife.Client.Models;

/// <summary>
/// How a grade is written on the grade charts and the average tiles, by the scale it is in. The German
/// scale keeps the one decimal ("2,0") the charts always had; every other scale writes what it has
/// (two decimals at most, no trailing zeros: "67,5", "12"). Numbers follow the UI language.
/// </summary>
public static class ChartGradeFormat
{
    public static string Label(decimal grade, GradeScale? scale) =>
        scale is null || scale.Kind == GradeScaleKind.GermanGrade
            ? LocalNumber.Grade(grade, "0.0")
            : LocalNumber.Number(grade, "0.##");

    /// <summary>A programme average the way the summary tiles show it: German keeps its two decimals ("2,00"), the other scales up to two.</summary>
    public static string Average(decimal average, GradeScale? scale) =>
        scale is null || scale.Kind == GradeScaleKind.GermanGrade
            ? LocalNumber.Grade(average)
            : LocalNumber.Number(average, "0.##");
}
