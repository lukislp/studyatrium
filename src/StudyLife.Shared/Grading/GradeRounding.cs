// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Text.Json.Serialization;

namespace StudyLife.Shared.Grading;

/// <summary>How a rounded grade is rounded; the string ids are persisted and never change.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RoundingMode>))]
public enum RoundingMode
{
    /// <summary>No rounding: the value is used as computed.</summary>
    [JsonStringEnumMemberName("none")] None,

    /// <summary>Round to the nearest, halves away from zero.</summary>
    [JsonStringEnumMemberName("half_up")] HalfUp,

    /// <summary>Cut off the surplus decimals (many German exam regulations do this).</summary>
    [JsonStringEnumMemberName("truncate")] Truncate,
}

/// <summary>
/// Rounding applied to a computed average. <see cref="None"/> (Decimals must be 0) leaves the
/// value untouched; otherwise <see cref="Decimals"/> (0-3) decimals are kept. This is about the
/// grade itself, not display: <c>StudyMetrics.FormatGrade</c> still rounds only for output.
/// </summary>
public sealed record GradeRounding(RoundingMode Mode, int Decimals)
{
    /// <summary>The shared "no rounding" value.</summary>
    public static GradeRounding None { get; } = new(RoundingMode.None, 0);

    /// <summary>Round half up to <paramref name="decimals"/> decimals.</summary>
    public static GradeRounding HalfUp(int decimals) => new(RoundingMode.HalfUp, decimals);

    /// <summary>Truncate to <paramref name="decimals"/> decimals.</summary>
    public static GradeRounding Truncate(int decimals) => new(RoundingMode.Truncate, decimals);

    /// <summary>Applies the rounding. Call only on a scheme that passed validation (Decimals 0-3).</summary>
    public decimal Apply(decimal value) => Mode switch
    {
        RoundingMode.HalfUp => Math.Round(value, Decimals, MidpointRounding.AwayFromZero),
        RoundingMode.Truncate => Math.Round(value, Decimals, MidpointRounding.ToZero),
        _ => value,
    };
}
