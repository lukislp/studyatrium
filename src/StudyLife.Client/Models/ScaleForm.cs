// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Shared.Grading;

namespace StudyLife.Client.Models;

/// <summary>
/// The editable state of one grade scale together with its pass mark: what the scheme editor of a
/// programme and the grading override of a course both edit. Plain data, no UI. The rules of what is
/// a valid scale stay in <see cref="GradingSchemeRules"/> (Shared); this class only decides which
/// fields a kind has (<see cref="ShowRange"/>, <see cref="ShowPassMark"/>) and which values a freshly
/// chosen kind starts with, so the form never shows a field that the kind does not have.
/// </summary>
public sealed class ScaleForm
{
    public GradeScaleKind Kind { get; private set; } = GradeScaleKind.GermanGrade;
    public decimal Min { get; set; } = 1.0m;
    public decimal Max { get; set; } = 5.0m;
    public bool HigherIsBetter { get; set; }
    public decimal PassMark { get; set; } = 4.0m;

    /// <summary>Only a points scale has a range of its own; the other kinds are fixed.</summary>
    public bool ShowRange => Kind == GradeScaleKind.Points;

    /// <summary>A pass/fail scale passes with 1, so there is no pass mark to enter.</summary>
    public bool ShowPassMark => Kind != GradeScaleKind.PassFail;

    public static ScaleForm From(GradeScale scale, decimal passMark) => new()
    {
        Kind = scale.Kind,
        Min = scale.Min,
        Max = scale.Max,
        HigherIsBetter = scale.HigherIsBetter,
        PassMark = passMark,
    };

    /// <summary>A scale of <paramref name="kind"/> with the values a user usually starts from.</summary>
    public static ScaleForm ForKind(GradeScaleKind kind)
    {
        var form = new ScaleForm();
        form.ChooseKind(kind);
        return form;
    }

    /// <summary>Switches the kind and resets range, direction and pass mark to what that kind starts with
    /// (they are meaningless for another kind). Choosing the kind that is already set changes nothing.</summary>
    public void ChooseKind(GradeScaleKind kind)
    {
        if (kind == Kind) return;
        Kind = kind;
        switch (kind)
        {
            case GradeScaleKind.GermanGrade:
                Set(GradeScale.German, 4.0m);
                break;
            case GradeScaleKind.Percentage:
                Set(GradeScale.Percentage, 50m);
                break;
            case GradeScaleKind.PassFail:
                Set(GradeScale.PassFail, 1m);
                break;
            default:
                Set(GradeScale.Points(0m, 15m, true), 5m);
                break;
        }
    }

    private void Set(GradeScale scale, decimal passMark)
    {
        Min = scale.Min;
        Max = scale.Max;
        HigherIsBetter = scale.HigherIsBetter;
        PassMark = passMark;
    }

    public GradeScale ToScale() => Kind switch
    {
        GradeScaleKind.GermanGrade => GradeScale.German,
        GradeScaleKind.Percentage => GradeScale.Percentage,
        GradeScaleKind.PassFail => GradeScale.PassFail,
        _ => GradeScale.Points(Min, Max, HigherIsBetter),
    };

    /// <summary>The pass mark as stored: 1 on a pass/fail scale whatever was typed before.</summary>
    public decimal EffectivePassMark => Kind == GradeScaleKind.PassFail ? 1m : PassMark;
}
