// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Text.Json;
using StudyLife.Shared.Grading;

namespace StudyLife.Shared.Tests.Grading;

/// <summary>
/// The one mapping from the API's assessment rows to the calculator's inputs, used by the server's read model
/// and by the client (the assessment editor's projection, the offline summaries): ordering, groups, a stray
/// group reference, the course's own scale, and the GradingContext that carries it all over the wire.
/// </summary>
public class AssessmentInputsTests
{
    private static AssessmentDto A(int id, decimal weight, decimal? score, int sort = 0, int? group = null) =>
        new() { Id = id, CourseId = 1, Name = "a" + id, Weight = weight, Score = score, SortOrder = sort, GroupId = group };

    private static AssessmentGroupDto G(int id, decimal weight, int sort = 0) =>
        new() { Id = id, CourseId = 1, Name = "g" + id, Weight = weight, SortOrder = sort };

    [Fact]
    public void Build_OrdersBySortOrderThenId_AndSeparatesGroups()
    {
        var (top, groups) = AssessmentInputs.Build(
            [A(3, 1m, 3.0m, 1), A(1, 2m, 1.0m, 1), A(2, 3m, 2.0m, 0), A(4, 5m, 4.0m, 0, group: 9)],
            [G(9, 10m)]);

        Assert.Equal(new decimal[] { 3m, 2m, 1m }, top.Select(t => t.Weight));
        var group = Assert.Single(groups);
        Assert.Equal(10m, group.Weight);
        Assert.Equal(5m, Assert.Single(group.Items).Weight);
    }

    [Fact]
    public void Build_TreatsAStrayGroupReferenceAsTopLevel_AndKeepsEmptyGroups()
    {
        var (top, groups) = AssessmentInputs.Build([A(1, 1m, 2.0m, 0, group: 99)], [G(5, 1m)]);

        Assert.Single(top);
        Assert.Empty(Assert.Single(groups).Items);
    }

    [Fact]
    public void ForCourse_CarriesTheCoursesOwnScale_AndItsFinalGrade()
    {
        var data = new CourseGradingData(new CourseScaleOverride(GradeScale.Percentage, 40m), PassRule.EveryAssessment, [], []);
        var rows = new CourseAssessmentsDto { CourseId = 1, Assessments = { A(1, 1m, 65m) } };

        var input = AssessmentInputs.ForCourse(1, data, rows, finalGrade: 70m);

        Assert.Equal(1, input.CourseId);
        Assert.Equal(GradeScale.Percentage, input.ScaleOverride!.Scale);
        Assert.Equal(PassRule.EveryAssessment, input.PassRuleOverride);
        Assert.Equal(70m, input.OverrideGrade);
        Assert.Equal(65m, Assert.Single(input.Assessments).Grade);
    }

    [Fact]
    public void ForCourse_WithoutOverrides_UsesTheProgrammesScheme_AndTheCalculatorAgrees()
    {
        var rows = new CourseAssessmentsDto { CourseId = 1, Assessments = { A(1, 60m, 2.0m), A(2, 40m, 3.0m, 1) } };

        var result = CourseGradeCalculator.Calculate(AssessmentInputs.ForCourse(1, null, rows, null), GradingPresets.Germany);

        Assert.Equal(2.4m, result.Grade);
        Assert.Equal(GradeSource.Derived, result.Source);
    }

    // ── GradingContext on the wire ──────────────────────────────────────────

    private static GradingContext Context() => new(
        new GradingScheme(GradeScale.Percentage, 40m, GradeRounding.HalfUp(1), PassRule.AverageOnly, GradeAggregation.CreditWeighted,
            new[] { new ClassificationBand(70m, "uk.first"), ClassificationBand.User(40m, "Pass") }),
        new Dictionary<int, CourseGradingData>
        {
            [7] = new(new CourseScaleOverride(GradeScale.German, 4.0m), PassRule.EveryAssessment,
                [new AssessmentInput(60m, 2.0m)], [new AssessmentGroupInput(40m, [new AssessmentInput(1m, null), new AssessmentInput(1m, 1.0m)])]),
        });

    [Fact]
    public void AGradingContext_SurvivesTheWire_WithWebOptionsAndWithTheGeneratedContext()
    {
        var original = Context();

        foreach (var json in new[]
        {
            JsonSerializer.Serialize(original, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
            JsonSerializer.Serialize(original, StudyLifeJsonContext.Default.GradingContext),
        })
        {
            var back = JsonSerializer.Deserialize(json, StudyLifeJsonContext.Default.GradingContext)!;
            var webBack = JsonSerializer.Deserialize<GradingContext>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

            foreach (var context in new[] { back, webBack })
            {
                Assert.Equal(JsonSerializer.Serialize(original.Scheme, StudyLifeJsonContext.Default.GradingScheme), JsonSerializer.Serialize(context.Scheme, StudyLifeJsonContext.Default.GradingScheme));
                var data = context.Courses[7];
                Assert.Equal(GradeScaleKind.GermanGrade, data.ScaleOverride!.Scale.Kind);
                Assert.Equal(PassRule.EveryAssessment, data.PassRuleOverride);
                Assert.Equal(60m, Assert.Single(data.Assessments).Weight);
                Assert.Equal(new decimal?[] { null, 1.0m }, Assert.Single(data.Groups).Items.Select(i => i.Grade));
            }
        }
    }

    [Fact]
    public void TheAssessmentsDto_SurvivesTheGeneratedContext()
    {
        var rows = new CourseAssessmentsDto { CourseId = 3, Groups = { G(1, 5m) }, Assessments = { A(2, 1m, null, 0, 1) } };

        var json = JsonSerializer.Serialize(rows, StudyLifeJsonContext.Default.CourseAssessmentsDto);
        var back = JsonSerializer.Deserialize(json, StudyLifeJsonContext.Default.CourseAssessmentsDto)!;

        Assert.Equal(3, back.CourseId);
        Assert.Equal(1, Assert.Single(back.Assessments).GroupId);
        Assert.Equal("g1", Assert.Single(back.Groups).Name);
    }

    [Fact]
    public void GermanyWithoutAssessments_IsTheSameWhetherTheContextIsNullOrTheGermanyContext()
    {
        var goals = new[] { new CourseGoalDto { CourseId = 1, Grade = 1.7m }, new CourseGoalDto { CourseId = 2, Grade = 2.3m } };
        var courses = new[] { new CourseDto { Id = 1, Ects = 5 }, new CourseDto { Id = 2, Ects = 10 } };

        var none = ProgrammeGrades.Calculate(goals, courses, null);
        var germany = ProgrammeGrades.Calculate(goals, courses, GradingContext.Germany);
        var roundTripped = ProgrammeGrades.Calculate(goals, courses,
            JsonSerializer.Deserialize(JsonSerializer.Serialize(GradingContext.Germany, StudyLifeJsonContext.Default.GradingContext), StudyLifeJsonContext.Default.GradingContext));

        Assert.Equal(none.Result.Grade, germany.Result.Grade);
        Assert.Equal(none.Result.Grade, roundTripped.Result.Grade);
        Assert.Equal((1.7m * 5 + 2.3m * 10) / 15, none.Result.Grade);
    }
}
