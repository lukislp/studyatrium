// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Shared.Grading;

namespace StudyLife.Shared.Tests.Grading;

/// <summary>Small builders so the calculation tests read as data.</summary>
internal static class GradingTestData
{
    public static AssessmentInput Item(decimal weight, decimal? grade = null) => new(weight, grade);

    public static AssessmentGroupInput Group(decimal weight, params AssessmentInput[] items) => new(weight, items);

    public static CourseGradeInput Course(
        AssessmentInput[]? items = null,
        AssessmentGroupInput[]? groups = null,
        decimal? overrideGrade = null,
        int id = 1,
        int ects = 5,
        int semester = 1,
        bool archived = false,
        CourseScaleOverride? scale = null,
        PassRule? passRule = null) =>
        new(id, ects, semester, archived, scale, passRule,
            items ?? Array.Empty<AssessmentInput>(),
            groups ?? Array.Empty<AssessmentGroupInput>(),
            overrideGrade);

    public static GradingScheme WithRounding(GradeRounding rounding) => GradingPresets.Germany with { Rounding = rounding };

    public static GradingScheme WithPassRule(PassRule rule) => GradingPresets.Germany with { PassRule = rule };

    /// <summary>A UK-like percentage scheme: pass mark 40, bands first/2:1.</summary>
    public static GradingScheme Percentage(GradeAggregation? aggregation = null, GradeRounding? rounding = null) => new(
        GradeScale.Percentage,
        40m,
        rounding ?? GradeRounding.None,
        PassRule.AverageOnly,
        aggregation ?? GradeAggregation.CreditWeighted,
        [new ClassificationBand(70, "first"), new ClassificationBand(60, "upper_second"), new ClassificationBand(40, "pass")]);
}
