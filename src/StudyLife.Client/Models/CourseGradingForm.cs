// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Shared;
using StudyLife.Shared.Grading;

namespace StudyLife.Client.Models;

/// <summary>
/// A course's own grading, as the course editor shows it: <see cref="Scale"/> null = "like the
/// programme", <see cref="PassRule"/> null = "like the programme". It remembers what the course had
/// when it was loaded, because the PUT has "absent = unchanged" semantics (see
/// <see cref="UpdateStudyProgramCourseDto"/>): only what the user changed is sent, and taking an
/// override away is the explicit <c>clearGradingOverride</c>, sent only when the course had one.
/// </summary>
public sealed class CourseGradingForm
{
    private readonly CourseScaleOverride? _loadedScale;
    private readonly PassRule? _loadedPassRule;

    public CourseGradingForm() { }

    private CourseGradingForm(CourseScaleOverride? scale, PassRule? passRule)
    {
        _loadedScale = scale;
        _loadedPassRule = passRule;
        Scale = scale == null ? null : ScaleForm.From(scale.Scale, scale.PassMark);
        PassRule = passRule;
    }

    /// <summary>Starts from what the programme's structure says the course has (both null = like the programme).</summary>
    public static CourseGradingForm From(CourseScaleOverride? scale, PassRule? passRule) => new(scale, passRule);

    /// <summary>The course's own scale and pass mark; null = the programme's.</summary>
    public ScaleForm? Scale { get; private set; }

    /// <summary>The course's own pass rule; null = the programme's.</summary>
    public PassRule? PassRule { get; set; }

    /// <summary>Whether the course has an own scale or pass rule at the moment.</summary>
    public bool IsOverridden => Scale != null || PassRule != null;

    /// <summary>Picks the course's scale kind; null goes back to "like the programme".</summary>
    public void ChooseScale(GradeScaleKind? kind)
    {
        if (kind is not { } k) Scale = null;
        else if (Scale == null) Scale = ScaleForm.ForKind(k);
        else Scale.ChooseKind(k);
    }

    public CourseScaleOverride? ScaleOverride => Scale == null ? null : new CourseScaleOverride(Scale.ToScale(), Scale.EffectivePassMark);

    /// <summary>What <see cref="CourseGradingOverrideRules"/> finds wrong with the override.</summary>
    public IReadOnlyList<GradingSchemeError> Validate() => CourseGradingOverrideRules.Validate(ScaleOverride, PassRule);

    /// <summary>Writes the change onto the course of the PUT. Nothing changed = nothing set. A part that was
    /// taken away needs <c>clearGradingOverride</c> (which drops both parts first), so a part that stays is
    /// sent again with it.</summary>
    public void ApplyTo(UpdateStudyProgramCourseDto course)
    {
        var scale = ScaleOverride;
        var removed = (_loadedScale != null && scale == null) || (_loadedPassRule != null && PassRule == null);
        course.ClearGradingOverride = removed;
        course.ScaleOverride = scale != null && (removed || scale != _loadedScale) ? scale : null;
        course.PassRuleOverride = PassRule != null && (removed || PassRule != _loadedPassRule) ? PassRule : null;
    }
}
