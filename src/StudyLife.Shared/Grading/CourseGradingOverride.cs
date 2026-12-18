// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

namespace StudyLife.Shared.Grading;

/// <summary>
/// What one course overrides of its programme's grading scheme, as persisted (one JSON value on
/// the course): its own scale with pass mark, and/or its own pass rule. Null parts mean "the
/// programme's". The two halves are what <see cref="CourseGradeInput"/> reads as
/// <c>ScaleOverride</c> and <c>PassRuleOverride</c>.
/// </summary>
public sealed record CourseGradingOverride(CourseScaleOverride? Scale, PassRule? PassRule)
{
    /// <summary>True when nothing is overridden (such a value is never stored).</summary>
    public bool IsEmpty => Scale is null && PassRule is null;

    /// <summary>
    /// What a course holds after an edit that may carry only part of the override: a null part of
    /// the edit leaves that part as it was (an older client that does not know the fields must not
    /// wipe them), <paramref name="clear"/> first drops everything the course had, and a sent part
    /// then replaces the stored one. A new course passes <c>null</c> as <paramref name="existing"/>.
    /// </summary>
    public static CourseGradingOverride Merge(
        CourseGradingOverride? existing, CourseScaleOverride? scale, PassRule? passRule, bool clear)
    {
        var kept = clear ? null : existing;
        return new CourseGradingOverride(scale ?? kept?.Scale, passRule ?? kept?.PassRule);
    }

    /// <summary>
    /// The scheme that applies to the course: <paramref name="programme"/> with this override on
    /// top. Delegates to <see cref="CourseGradeInput.ResolveScheme"/>, so the rule lives in one place.
    /// </summary>
    public GradingScheme ApplyTo(GradingScheme programme) =>
        (CourseGradeInput.WithFinalGrade(0, 0, 1, null) with { ScaleOverride = Scale, PassRuleOverride = PassRule })
            .ResolveScheme(programme);
}

/// <summary>Validation of a course's scale/pass-rule override: pure, no I/O.</summary>
public static class CourseGradingOverrideRules
{
    /// <summary>
    /// All problems of the override parts, in a stable order; empty when valid (and when both parts
    /// are null). A scale override is held to the same rules as a programme scale: canonical fixed
    /// kinds, a sound points range, a pass mark inside the scale and not the best value. Fields are
    /// "scaleOverride.scale...", "scaleOverride.passMark" and "passRuleOverride".
    /// </summary>
    public static IReadOnlyList<GradingSchemeError> Validate(CourseScaleOverride? scale, PassRule? passRule)
    {
        var errors = new List<GradingSchemeError>();
        if (scale is not null)
        {
            if (scale.Scale is null)
            {
                errors.Add(new GradingSchemeError(GradingSchemeErrorCode.MissingValue, "scaleOverride.scale"));
            }
            else
            {
                // The scale and pass mark rules of a scheme apply unchanged; everything else of the
                // probe scheme is the (valid) Germany preset, so only those two parts can fail.
                var probe = GradingPresets.Germany with { Scale = scale.Scale, PassMark = scale.PassMark };
                foreach (var error in GradingSchemeRules.Validate(probe))
                {
                    if (error.Field.StartsWith("scale", StringComparison.Ordinal) || error.Field == "passMark")
                        errors.Add(error with { Field = "scaleOverride." + error.Field });
                }
            }
        }
        if (passRule is { } rule && !Enum.IsDefined(rule))
            errors.Add(new GradingSchemeError(GradingSchemeErrorCode.UnknownValue, "passRuleOverride"));
        return errors;
    }
}
