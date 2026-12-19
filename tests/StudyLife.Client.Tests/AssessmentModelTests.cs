// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Text.Json;
using StudyLife.Client.I18nText;
using StudyLife.Client.Models;
using StudyLife.Client.Services;
using StudyLife.Shared;
using StudyLife.Shared.Grading;

namespace StudyLife.Client.Tests;

/// <summary>The assessment editor without any UI: the drafts and their rules, the numbers and sentences the
/// board and its views give (all four projection answers), the reorder plan and the server's coded answer.</summary>
[Collection(LocalDateStateCollection.Name)]
public class AssessmentModelTests : IDisposable
{
    private readonly string _language = LocalDate.Language;

    public AssessmentModelTests() => LocalDate.Language = "en";

    public void Dispose() => LocalDate.Language = _language;

    internal static AssessmentText Texts()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "StudyLife.sln"))) dir = dir.Parent;
        var path = Path.Combine(dir!.FullName, "src", "StudyLife.Client", "i18ntext", "AssessmentText.en.json");
        var table = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path))!;
        var texts = new AssessmentText();
        foreach (var field in typeof(AssessmentText).GetFields().Where(f => f.FieldType == typeof(string) && !f.IsStatic))
            field.SetValue(texts, table[field.Name]);
        return texts;
    }

    private static readonly GradingScheme Percent = new(
        GradeScale.Percentage, 40m, GradeRounding.HalfUp(1), PassRule.AverageOnly, GradeAggregation.CreditWeighted,
        new[] { ClassificationBand.User(70m, "First"), ClassificationBand.User(40m, "Pass") });

    private static AssessmentDto A(int id, string name, decimal weight, decimal? score, int sort = 0, int? group = null) =>
        new() { Id = id, CourseId = 7, Name = name, Weight = weight, Score = score, SortOrder = sort, GroupId = group };

    private static CourseAssessmentBoard Board(GradingScheme scheme, decimal? finalGrade, params AssessmentDto[] rows) =>
        new(7, scheme, null, new CourseAssessmentsDto { CourseId = 7, Assessments = rows.ToList() }, finalGrade);

    private static CourseAssessmentBoard Board(GradingScheme scheme, CourseAssessmentsDto rows, decimal? finalGrade = null) =>
        new(7, scheme, null, rows, finalGrade);

    // ── Drafts ──────────────────────────────────────────────────────────────

    [Fact]
    public void ANewDraft_IsOutstanding_WithWeightOne()
    {
        var draft = AssessmentDraft.New();

        Assert.False(draft.Graded);
        Assert.Equal("1", draft.WeightText);
        var request = draft.ToRequest(GradeScale.German);
        Assert.Null(request.Score);
        Assert.Equal(1m, request.Weight);
    }

    [Theory]
    [InlineData("2,3", 2.3)]
    [InlineData("2.3", 2.3)]
    [InlineData(" 1 ", 1.0)]
    public void AGermanScore_IsReadWithCommaOrPoint(string typed, double expected)
    {
        var draft = new AssessmentDraft { Name = "Exam", Graded = true, ScoreText = typed };

        Assert.Empty(draft.Validate(GradeScale.German));
        Assert.Equal((decimal)expected, draft.ToRequest(GradeScale.German).Score);
    }

    [Theory]
    [InlineData("0.9")]
    [InlineData("5,1")]
    [InlineData("abc")]
    [InlineData("")]
    public void AGradedDraft_NeedsAScoreOnTheScale(string typed)
    {
        var draft = new AssessmentDraft { Name = "Exam", Graded = true, ScoreText = typed };

        var error = Assert.Single(draft.Validate(GradeScale.German));
        Assert.Equal(AssessmentErrorCode.ScoreOutOfScale, error.Code);
        Assert.Equal("score", error.Field);
    }

    [Fact]
    public void AnOutstandingDraft_IgnoresWhatIsTypedInTheScoreField()
    {
        var draft = new AssessmentDraft { Name = "Exam", Graded = false, ScoreText = "99" };

        Assert.Empty(draft.Validate(GradeScale.German));
        Assert.Null(draft.ToRequest(GradeScale.German).Score);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public void OnAPassFailScale_TheToggleIsTheScore(bool passed, int expected)
    {
        var draft = new AssessmentDraft { Name = "Lab", Graded = true, Passed = passed };

        Assert.Empty(draft.Validate(GradeScale.PassFail));
        Assert.Equal(expected, draft.ToRequest(GradeScale.PassFail).Score);
    }

    [Fact]
    public void APassFailDraft_RoundTripsThroughTheDto()
    {
        var failed = AssessmentDraft.From(A(1, "Lab", 1m, 0m), GradeScale.PassFail);
        var open = AssessmentDraft.From(A(2, "Lab 2", 1m, null), GradeScale.PassFail);

        Assert.True(failed.Graded);
        Assert.False(failed.Passed);
        Assert.False(open.Graded);
    }

    [Theory]
    [InlineData("", AssessmentErrorCode.NameEmpty)]
    [InlineData("   ", AssessmentErrorCode.NameEmpty)]
    public void AnEmptyName_IsRejectedByTheSharedRules(string name, AssessmentErrorCode code)
    {
        var draft = new AssessmentDraft { Name = name };

        Assert.Contains(draft.Validate(GradeScale.German), e => e.Code == code && e.Field == "name");
    }

    [Fact]
    public void ATooLongName_AndAnOutOfRangeWeight_AreRejectedWithTheirFields()
    {
        var long_ = new AssessmentDraft { Name = new string('x', AssessmentRules.MaxNameLength + 1) };
        var heavy = new AssessmentDraft { Name = "Exam", WeightText = "1001" };
        var negative = new AssessmentDraft { Name = "Exam", WeightText = "-1" };
        var junk = new AssessmentDraft { Name = "Exam", WeightText = "abc" };

        Assert.Contains(long_.Validate(GradeScale.German), e => e.Code == AssessmentErrorCode.NameTooLong);
        Assert.Contains(heavy.Validate(GradeScale.German), e => e.Code == AssessmentErrorCode.WeightTooLarge && e.Field == "weight");
        Assert.Contains(negative.Validate(GradeScale.German), e => e.Code == AssessmentErrorCode.WeightNegative);
        Assert.Contains(junk.Validate(GradeScale.German), e => e.Field == "weight");
    }

    [Fact]
    public void TheRequest_CarriesGroupDueDateAndTrimmedName_AndAPutKeepsTheOrder()
    {
        var draft = new AssessmentDraft { Name = "  Exam ", WeightText = "60", GroupId = 3, DueDate = "2026-07-01" };

        var request = draft.ToRequest(GradeScale.Percentage);

        Assert.Equal("Exam", request.Name);
        Assert.Equal(60m, request.Weight);
        Assert.Equal(3, request.GroupId);
        Assert.Equal(new DateTime(2026, 7, 1), request.DueDate);
        Assert.Null(request.SortOrder);
        Assert.Equal(4, draft.ToRequest(GradeScale.Percentage, sortOrder: 4).SortOrder);
    }

    [Fact]
    public void EditingADraft_ShowsTheStoredValuesInTheFieldFormat()
    {
        var dto = A(5, "Exam", 0.5m, 2.3m, group: 2);
        dto.DueDate = new DateTime(2026, 7, 1);

        var draft = AssessmentDraft.From(dto, GradeScale.German);

        Assert.Equal(5, draft.Id);
        Assert.Equal(2, draft.GroupId);
        Assert.True(draft.Graded);
        Assert.Equal("0.5", draft.WeightText);
        Assert.Equal("2.3", draft.ScoreText);
        Assert.Equal("2026-07-01", draft.DueDate);
    }

    [Fact]
    public void AGroupDraft_UsesTheGroupRules_AndTheMovedRequestsCarryEverythingUnchanged()
    {
        var empty = new AssessmentGroupDraft { Name = "", WeightText = "x" };
        var good = new AssessmentGroupDraft { Name = " Quizzes ", WeightText = "20" };
        var group = new AssessmentGroupDto { Id = 9, CourseId = 7, Name = "Quizzes", Weight = 20m, SortOrder = 1 };
        var item = A(3, "Exam", 60m, 1.7m, sort: 2, group: 9);
        item.DueDate = new DateTime(2026, 7, 1);

        Assert.NotEmpty(empty.Validate());
        Assert.Empty(good.Validate());
        Assert.Equal("Quizzes", good.ToRequest().Name);
        var movedGroup = AssessmentRequests.Moved(group, 4);
        Assert.Equal((group.Name, group.Weight, 4), (movedGroup.Name, movedGroup.Weight, movedGroup.SortOrder));
        var moved = AssessmentRequests.Moved(item, 0);
        Assert.Equal(("Exam", 60m, 1.7m, 9, new DateTime(2026, 7, 1), 0), (moved.Name, moved.Weight, moved.Score, moved.GroupId, moved.DueDate, moved.SortOrder));
    }

    // ── Number format ───────────────────────────────────────────────────────

    [Fact]
    public void Numbers_FollowTheScale()
    {
        Assert.Equal("2.0", AssessmentFormat.Score(2m, GradeScale.German));
        Assert.Equal("65", AssessmentFormat.Score(65m, GradeScale.Percentage));
        Assert.Equal("", AssessmentFormat.ScoreInput(null, GradeScale.German));
        Assert.Equal("0.5", AssessmentFormat.Weight(0.5m));
        Assert.Equal("60", AssessmentFormat.Percent(0.6m));
        Assert.Equal("59", AssessmentFormat.Percent(0.599m));
    }

    [Fact]
    public void ARequiredAverage_RoundsToTheSafeSide()
    {
        // 63.333...: a higher-is-better scale rounds up, a lower-is-better one down - never below what is needed.
        Assert.Equal("63.34", AssessmentFormat.Required(63.3333m, GradeScale.Percentage));
        Assert.Equal("1.66", AssessmentFormat.Required(1.6666m, GradeScale.German));
        Assert.Equal("100", AssessmentFormat.Required(100m, GradeScale.Percentage));
    }

    // ── Result ──────────────────────────────────────────────────────────────

    [Fact]
    public void AHalfGradedCourse_IsProvisional_WithItsShareAndBand()
    {
        var board = Board(Percent, null, A(1, "Quiz", 40m, 80m), A(2, "Exam", 60m, null, sort: 1));
        var view = AssessmentResultView.Build(board, Texts(), GradingTextsTests.Texts("en"));

        Assert.Equal("80.0", view.GradeText);
        Assert.Equal("Provisional", view.StateText);
        Assert.Equal("40% graded", view.ShareText);
        Assert.Equal("Not decided yet", view.PassText);
        Assert.Equal("Level: First", view.BandName);
        Assert.False(view.FinalGradeWins);
        Assert.Equal("Grade 80.0. Provisional. 40% graded. Not decided yet. Level: First", view.Announcement);
    }

    [Fact]
    public void AFullyGradedCourse_IsFinal()
    {
        var board = Board(Percent, null, A(1, "Quiz", 40m, 50m), A(2, "Exam", 60m, 60m, sort: 1));
        var view = AssessmentResultView.Build(board, Texts(), GradingTextsTests.Texts("en"));

        Assert.Equal("56.0", view.GradeText);
        Assert.Equal("Final", view.StateText);
        Assert.Equal("100% graded", view.ShareText);
    }

    [Fact]
    public void ACourseWithoutScores_HasNoGradeYet()
    {
        var board = Board(GradingPresets.Germany, null, A(1, "Exam", 1m, null));
        var view = AssessmentResultView.Build(board, Texts(), GradingTextsTests.Texts("en"));

        Assert.Null(view.GradeText);
        Assert.Equal("No grade yet", view.StateText);
        Assert.Equal("No grade yet. 0% graded", view.Announcement);
    }

    [Fact]
    public void AFinalGrade_WinsOverTheAssessments_AndIsSaidSo()
    {
        var board = Board(GradingPresets.Germany, 2.0m, A(1, "Exam", 1m, 4.0m));
        var view = AssessmentResultView.Build(board, Texts(), GradingTextsTests.Texts("en"));

        Assert.True(view.FinalGradeWins);
        Assert.Equal("2.00", view.GradeText);
        Assert.Equal("Final grade", view.StateText);
        Assert.Null(view.ShareText);
        Assert.Contains("Grade 2.00", view.Announcement);
    }

    [Fact]
    public void ACourseOnAPassFailScale_ShowsNoGradeNumber_ButItsPassState()
    {
        var scheme = new GradingScheme(GradeScale.PassFail, 1m, GradeRounding.None, PassRule.AverageOnly, GradeAggregation.CreditWeighted, Array.Empty<ClassificationBand>());
        var board = Board(scheme, null, A(1, "Lab", 1m, 1m));
        var view = AssessmentResultView.Build(board, Texts(), GradingTextsTests.Texts("en"));

        Assert.Null(view.GradeText);
        Assert.Equal("Passed", view.PassText);
    }

    // ── Projection (the four answers of the calculator) ─────────────────────

    private static CourseAssessmentBoard Open() => Board(Percent, null, A(1, "Quiz", 40m, 80m), A(2, "Exam", 60m, null, sort: 1));

    [Fact]
    public void Projection_Required_NamesTheAverageNeededInTheOutstandingOnes()
    {
        var view = AssessmentProjectionView.Build(Open(), "70", Texts());

        Assert.Equal(ProjectionState.Required, view.State);
        Assert.Equal("You need 63.34 on average in the outstanding assessments.", view.Message);
        Assert.False(view.IsError);
    }

    [Fact]
    public void Projection_AlreadySecured_WhenTheTargetIsMetWhateverComes()
    {
        var view = AssessmentProjectionView.Build(Open(), "30", Texts());

        Assert.Equal(ProjectionState.AlreadySecured, view.State);
        Assert.StartsWith("Already secure", view.Message);
    }

    [Fact]
    public void Projection_Unreachable_WhenEvenTheBestResultMissesIt()
    {
        var view = AssessmentProjectionView.Build(Open(), "100", Texts());

        Assert.Equal(ProjectionState.Unreachable, view.State);
        Assert.StartsWith("No longer reachable", view.Message);
    }

    [Fact]
    public void Projection_NothingOutstanding_WhenEverythingIsGraded_EvenWithoutATarget()
    {
        var board = Board(Percent, null, A(1, "Quiz", 40m, 80m), A(2, "Exam", 60m, 50m, sort: 1));

        Assert.Equal(ProjectionState.NothingOutstanding, AssessmentProjectionView.Build(board, "70", Texts()).State);
        Assert.Equal(ProjectionState.NothingOutstanding, AssessmentProjectionView.Build(board, "", Texts()).State);
    }

    [Fact]
    public void Projection_WithoutATarget_SaysNothing_AndABadTargetIsAnError()
    {
        Assert.Equal(ProjectionState.Idle, AssessmentProjectionView.Build(Open(), null, Texts()).State);
        var tooHigh = AssessmentProjectionView.Build(Open(), "101", Texts());
        var junk = AssessmentProjectionView.Build(Open(), "abc", Texts());

        Assert.Equal(ProjectionState.Invalid, tooHigh.State);
        Assert.True(tooHigh.IsError);
        Assert.Equal("Enter a target between 0 and 100.", tooHigh.Message);
        Assert.True(junk.IsError);
    }

    [Fact]
    public void Projection_GermanTargets_AcceptCommaAndAreCheckedAgainstTheScale()
    {
        var board = Board(GradingPresets.Germany, null, A(1, "Quiz", 1m, 2.0m), A(2, "Exam", 1m, null, sort: 1));

        var ok = AssessmentProjectionView.Build(board, "2,0", Texts());
        var bad = AssessmentProjectionView.Build(board, "0,5", Texts());

        Assert.Equal(ProjectionState.Required, ok.State);
        Assert.Contains("2", ok.Message);
        Assert.Equal(ProjectionState.Invalid, bad.State);
    }

    [Fact]
    public void Projection_HasNothingToSay_WithoutAssessments_ForPassFail_OrWithAFinalGrade()
    {
        var passFail = new GradingScheme(GradeScale.PassFail, 1m, GradeRounding.None, PassRule.AverageOnly, GradeAggregation.CreditWeighted, Array.Empty<ClassificationBand>());

        Assert.Equal(ProjectionState.NoAssessments, AssessmentProjectionView.Build(Board(Percent, (decimal?)null), "70", Texts()).State);
        Assert.Equal(ProjectionState.PassFail, AssessmentProjectionView.Build(Board(passFail, null, A(1, "Lab", 1m, null)), "1", Texts()).State);
        var manual = Board(Percent, 75m, A(1, "Quiz", 1m, null));
        Assert.Equal(ProjectionState.FinalGradeWins, AssessmentProjectionView.Build(manual, "70", Texts()).State);
        Assert.False(manual.CanProject);
    }

    [Fact]
    public void TheProjection_IsTheSharedCalculatorsOwnAnswer()
    {
        var board = Open();

        var direct = CourseGradeCalculator.Project(board.Input(), Percent, 70m);

        Assert.Equal(direct, board.Project(70m));
        Assert.Equal(ProjectionOutcome.Required, direct.Outcome);
    }

    // ── Structure and reorder ───────────────────────────────────────────────

    [Fact]
    public void TheBoard_SortsAndGroups_AndTreatsAStrayGroupReferenceAsTopLevel()
    {
        var rows = new CourseAssessmentsDto
        {
            CourseId = 7,
            Groups = { new AssessmentGroupDto { Id = 1, CourseId = 7, Name = "Quizzes", Weight = 20m, SortOrder = 5 } },
            Assessments =
            {
                A(10, "Quiz 2", 1m, null, sort: 2, group: 1),
                A(11, "Quiz 1", 1m, null, sort: 1, group: 1),
                A(12, "Exam", 80m, null, sort: 0),
                A(13, "Lost", 1m, null, sort: 3, group: 99),
            },
        };
        var board = Board(Percent, rows);

        Assert.Equal(new[] { 11, 10 }, board.MembersOf(1).Select(a => a.Id));
        Assert.Equal(new[] { 12, 13 }, board.TopLevel.Select(a => a.Id));
        Assert.Equal((2, 2), board.PositionOfAssessment(board.TopLevel[1]));
        Assert.Equal((1, 1), board.PositionOfGroup(board.Groups[0]));
    }

    [Fact]
    public void Moving_SwapsTheSortOrdersOfTwoNeighbours_AndNothingElse()
    {
        var board = Board(Percent, null, A(1, "A", 1m, null, 0), A(2, "B", 1m, null, 1), A(3, "C", 1m, null, 2));

        var up = board.MoveAssessment(3, -1);
        var down = board.MoveAssessment(1, +1);

        Assert.Equal(new[] { new SortChange(3, 1), new SortChange(2, 2) }, up);
        Assert.Equal(new[] { new SortChange(2, 0), new SortChange(1, 1) }, down);
    }

    [Fact]
    public void Moving_AtTheEdges_DoesNothing()
    {
        var board = Board(Percent, null, A(1, "A", 1m, null, 0), A(2, "B", 1m, null, 1));

        Assert.Empty(board.MoveAssessment(1, -1));
        Assert.Empty(board.MoveAssessment(2, +1));
        Assert.Empty(board.MoveAssessment(99, +1));
    }

    [Fact]
    public void Moving_WithTiedSortOrders_NumbersTheListAfresh_SoTheMoveTakesEffect()
    {
        var board = Board(Percent, null, A(1, "A", 1m, null, 0), A(2, "B", 1m, null, 0), A(3, "C", 1m, null, 0));

        var changes = board.MoveAssessment(3, -1);

        // Order by id: A B C; C moves up: A C B -> sort 0 1 2; A keeps 0, so only C and B change.
        Assert.Equal(new[] { new SortChange(3, 1), new SortChange(2, 2) }, changes);
    }

    [Fact]
    public void MovingAGroup_AndAnAssessmentInsideAGroup_StaysAmongItsSiblings()
    {
        var rows = new CourseAssessmentsDto
        {
            CourseId = 7,
            Groups =
            {
                new AssessmentGroupDto { Id = 1, CourseId = 7, Name = "G1", Weight = 1m, SortOrder = 0 },
                new AssessmentGroupDto { Id = 2, CourseId = 7, Name = "G2", Weight = 1m, SortOrder = 1 },
            },
            Assessments = { A(10, "In 1", 1m, null, 0, 1), A(11, "In 2", 1m, null, 1, 1), A(12, "Top", 1m, null, 0) },
        };
        var board = Board(Percent, rows);

        Assert.Equal(new[] { new SortChange(2, 0), new SortChange(1, 1) }, board.MoveGroup(2, -1));
        Assert.Equal(new[] { new SortChange(11, 0), new SortChange(10, 1) }, board.MoveAssessment(11, -1));
        Assert.Empty(board.MoveAssessment(12, -1));
    }

    [Fact]
    public void TheLimits_DisableAdding()
    {
        var rows = new CourseAssessmentsDto { CourseId = 7 };
        for (var i = 0; i < AssessmentRules.MaxAssessmentsPerCourse; i++) rows.Assessments.Add(A(i + 1, "x", 1m, null, i));
        for (var i = 0; i < AssessmentRules.MaxGroupsPerCourse; i++) rows.Groups.Add(new AssessmentGroupDto { Id = 1000 + i, CourseId = 7, Name = "g", Weight = 1m, SortOrder = i });

        var board = Board(Percent, rows);

        Assert.False(board.CanAddAssessment);
        Assert.False(board.CanAddGroup);
        Assert.True(Board(Percent, (decimal?)null).CanAddAssessment);
    }

    [Fact]
    public void ACourseWithItsOwnScale_UsesThatScaleForEverything()
    {
        var data = new CourseGradingData(new CourseScaleOverride(GradeScale.Percentage, 40m), null, [], []);
        var board = new CourseAssessmentBoard(7, GradingPresets.Germany, data, new CourseAssessmentsDto { CourseId = 7, Assessments = { A(1, "Exam", 1m, 65m) } }, null);

        Assert.Equal(GradeScaleKind.Percentage, board.Scale.Kind);
        Assert.Equal(65m, board.Result.Grade);
    }

    // ── Row names for screen readers ────────────────────────────────────────

    [Fact]
    public void ARowSummary_NamesTheRowItsWeightScoreAndDueDate()
    {
        var t = Texts();
        var graded = A(1, "Exam", 60m, 1.7m);
        graded.DueDate = new DateTime(2026, 7, 1);

        var open = AssessmentTexts.RowSummary(t, A(2, "Quiz", 40m, null), GradeScale.German);
        var done = AssessmentTexts.RowSummary(t, graded, GradeScale.German);

        Assert.Equal("Quiz, weight 40, outstanding", open);
        Assert.StartsWith("Exam, weight 60, 1.7, due ", done);
        Assert.Equal("Quizzes, weight 20", AssessmentTexts.GroupSummary(t, new AssessmentGroupDto { Name = "Quizzes", Weight = 20m }));
    }

    [Fact]
    public void EveryRuleCode_HasAMessage_PlacedOnTheFieldItBelongsTo()
    {
        var t = Texts();
        var errors = new[] { new AssessmentError(AssessmentErrorCode.NameEmpty, "name"), new AssessmentError(AssessmentErrorCode.ScoreOutOfScale, "score") };

        Assert.Equal("Enter a name with 1 to 120 characters.", AssessmentTexts.MessageFor(t, errors, GradeScale.German, "name"));
        Assert.Equal("Enter a score between 1.0 and 5.0.", AssessmentTexts.MessageFor(t, errors, GradeScale.German, "score"));
        Assert.Null(AssessmentTexts.MessageFor(t, errors, GradeScale.German, "weight"));
        Assert.Null(AssessmentTexts.UnplacedMessage(t, errors, GradeScale.German, "name", "score"));
        Assert.NotNull(AssessmentTexts.UnplacedMessage(t, errors, GradeScale.German, "name"));
        foreach (var code in Enum.GetValues<AssessmentErrorCode>())
            Assert.False(string.IsNullOrWhiteSpace(AssessmentTexts.ErrorText(t, code, GradeScale.German)), code.ToString());
    }

    // ── The server's coded answer ───────────────────────────────────────────

    [Fact]
    public void TheServersCodedAnswer_ReadsIntoRuleErrors()
    {
        var json = """{"type":"https://studyatrium.test/problems/assessment-invalid","status":400,"errors":[{"code":"score-out-of-scale","field":"score"},{"code":"name-empty","field":"name"}]}""";

        var errors = AssessmentProblem.TryParse(json);

        Assert.NotNull(errors);
        Assert.Equal(new[] { AssessmentErrorCode.ScoreOutOfScale, AssessmentErrorCode.NameEmpty }, errors!.Select(e => e.Code));
        Assert.Equal("score", errors![0].Field);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("""{"type":"something-else","errors":[]}""")]
    [InlineData("[1,2]")]
    public void AnythingElse_IsNotARuleAnswer(string? json) => Assert.Null(AssessmentProblem.TryParse(json));

    [Fact]
    public void EveryRuleCode_SurvivesItsKebabName()
    {
        foreach (var code in Enum.GetValues<AssessmentErrorCode>())
        {
            var kebab = System.Text.RegularExpressions.Regex.Replace(code.ToString(), "(?<!^)([A-Z])", "-$1").ToLowerInvariant();
            Assert.Equal(code, AssessmentProblem.ParseCode(kebab));
        }
    }
}
