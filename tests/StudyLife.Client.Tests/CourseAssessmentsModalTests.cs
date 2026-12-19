// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Bunit;
using StudyLife.Client.Components.Setup;
using StudyLife.Client.Services;
using StudyLife.Shared;
using StudyLife.Shared.Grading;

namespace StudyLife.Client.Tests;

/// <summary>The assessment editor of a course as the user meets it: the list with its groups, the grade the
/// assessments give, adding, editing, deleting and reordering through the API, the choice when a group is
/// deleted, the final grade that wins, the projection, and the read-only demo. Texts render as their keys
/// (see AiConsentFixtures.Register), so rows are found by position and class, not by name.</summary>
public class CourseAssessmentsModalTests : ConsentBunitTest
{
    private const int CourseId = 7;
    private const int ProgramId = 1;

    private static readonly GradingScheme PercentScheme = new(
        GradeScale.Percentage, 40m, GradeRounding.HalfUp(1), PassRule.AverageOnly, GradeAggregation.CreditWeighted,
        new[] { ClassificationBand.User(70m, "First") });

    private readonly ScriptedServer _server = new();
    private CourseAssessmentsDto _rows = new() { CourseId = CourseId };
    private int _removed;

    private static AssessmentDto A(int id, string name, decimal weight, decimal? score, int sort, int? group = null) =>
        new() { Id = id, CourseId = CourseId, Name = name, Weight = weight, Score = score, SortOrder = sort, GroupId = group };

    private static AssessmentGroupDto G(int id, string name, decimal weight, int sort) =>
        new() { Id = id, CourseId = CourseId, Name = name, Weight = weight, SortOrder = sort };

    private static HttpResponseMessage Json(object body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = JsonContent.Create(body, options: StudyLifeJson.Options) };

    private IRenderedComponent<CourseAssessmentsModal> Open(
        CourseAssessmentsDto? rows = null, bool demo = false, decimal? finalGrade = null, GradingScheme? scheme = null)
    {
        _rows = rows ?? _rows;
        _server.OnJson("GET api/auth/demo", new DemoInfoDto { Demo = demo });
        _server.On("GET api/studyprograms/1/grading-context",
            _ => Json(new GradingContext(scheme ?? PercentScheme, new Dictionary<int, CourseGradingData>())));
        _server.On("GET api/courses/7/assessments", _ => Json(_rows));
        AiConsentFixtures.Register(Ctx, _server);
        var cut = Render<CourseAssessmentsModal>(p => p
            .Add(c => c.CourseId, CourseId)
            .Add(c => c.CourseName, "Algorithms")
            .Add(c => c.ProgramId, ProgramId)
            .Add(c => c.FinalGrade, finalGrade)
            .Add(c => c.OnRemoveFinalGrade, () => { _removed++; })
            .Add(c => c.OnClose, () => { }));
        cut.WaitForElement(".as-result", ChainTimeout);
        return cut;
    }

    private static CourseAssessmentsDto Standard() => new()
    {
        CourseId = CourseId,
        Assessments = { A(1, "Quiz", 40m, 80m, 0), A(2, "Exam", 60m, null, 1) },
    };

    private static IReadOnlyList<IElement> Rows(IRenderedComponent<CourseAssessmentsModal> cut) => cut.FindAll("li.as-item");

    private static IElement RowButton(IRenderedComponent<CourseAssessmentsModal> cut, int row, int index) =>
        Rows(cut)[row].QuerySelectorAll("button.as-icon-btn")[index];

    private const int Up = 0, Down = 1, Edit = 2, Delete = 3;

    private static IElement ListButton(IRenderedComponent<CourseAssessmentsModal> cut, string textKey) =>
        cut.FindAll(".as-list button").First(b => b.TextContent.Contains(textKey));

    private static IElement FormDialog(IRenderedComponent<CourseAssessmentsModal> cut) => cut.WaitForElement("dialog .as-form-modal", ChainTimeout);

    private static IElement FormButton(IRenderedComponent<CourseAssessmentsModal> cut, string textKey) =>
        cut.FindAll("dialog button").First(b => b.TextContent.Trim() == textKey);

    // ── What is shown ───────────────────────────────────────────────────────

    [Fact]
    public void TheAssessments_AreListedByName_WithTheirGroupsFirst()
    {
        var rows = new CourseAssessmentsDto
        {
            CourseId = CourseId,
            Groups = { G(9, "Quizzes", 20m, 0) },
            Assessments = { A(1, "Quiz 1", 1m, 70m, 0, 9), A(2, "Exam", 80m, null, 0) },
        };
        var cut = Open(rows);

        var group = cut.Find("li.as-group");
        Assert.Contains("Quizzes", group.QuerySelector(".as-name")!.TextContent);
        Assert.Contains("Quiz 1", group.QuerySelectorAll("li.as-item")[0].TextContent);
        Assert.Contains("Exam", cut.FindAll("li.as-item").Last().TextContent);
        Assert.Equal(2, Rows(cut).Count);
    }

    [Fact]
    public void TheResult_IsProvisionalWithItsShare_AndSpokenInAPoliteLiveRegion()
    {
        var cut = Open(Standard());

        var summary = cut.Find(".as-summary");
        Assert.Equal("status", summary.GetAttribute("role"));
        Assert.Equal("polite", summary.GetAttribute("aria-live"));
        Assert.Contains("AssessmentResultProvisional", summary.TextContent);
        Assert.Contains("AssessmentResultShare", summary.TextContent);
        Assert.Matches(@"80[.,]0", cut.Find(".as-grade").TextContent);
        Assert.Equal("true", cut.Find(".as-grade").GetAttribute("aria-hidden"));
    }

    [Fact]
    public void AnEmptyCourse_SaysSoAndOffersToAdd()
    {
        var cut = Open();

        Assert.Empty(Rows(cut));
        Assert.Contains("AssessmentEmpty", cut.Find(".as-list").TextContent);
        Assert.NotNull(ListButton(cut, "AssessmentAddButton"));
    }

    [Fact]
    public void WhenTheCourseCantBeLoaded_ADistinctMessageIsShown()
    {
        _server.OnJson("GET api/auth/demo", new DemoInfoDto { Demo = false });
        _server.On("GET api/studyprograms/1/grading-context", _ => Json(new GradingContext(PercentScheme, new Dictionary<int, CourseGradingData>())));
        _server.On("GET api/courses/7/assessments", _ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        AiConsentFixtures.Register(Ctx, _server);

        var cut = Render<CourseAssessmentsModal>(p => p.Add(c => c.CourseId, CourseId).Add(c => c.ProgramId, ProgramId));

        cut.WaitForAssertion(() => Assert.Contains("AssessmentLoadError", cut.Markup), ChainTimeout);
        Assert.Empty(cut.FindAll(".as-list"));
    }

    // ── Add and edit ────────────────────────────────────────────────────────

    [Fact]
    public void Adding_PostsTheAssessment_ReloadsAndClosesTheForm()
    {
        var cut = Open();
        _server.On("POST api/courses/7/assessments", _ =>
        {
            _rows.Assessments.Add(A(5, "Midterm", 30m, null, 0));
            return Json(A(5, "Midterm", 30m, null, 0), HttpStatusCode.Created);
        });

        ListButton(cut, "AssessmentAddButton").Click();
        var form = FormDialog(cut);
        form.QuerySelector("input.input")!.Input("Midterm");
        form.QuerySelectorAll("input.input")[1].Input("30");
        FormButton(cut, "AssessmentSaveButton").Click();

        cut.WaitForAssertion(() => Assert.Single(Rows(cut)), ChainTimeout);
        Assert.Equal(1, _server.Count("POST api/courses/7/assessments"));
        Assert.Contains("\"name\":\"Midterm\"", _server.Bodies.Last());
        Assert.Contains("\"weight\":30", _server.Bodies.Last());
        Assert.Empty(cut.FindAll("dialog .as-form-modal"));
    }

    [Fact]
    public void ABadDraft_IsNotSent_AndTheFieldNamesItsError()
    {
        var cut = Open();

        ListButton(cut, "AssessmentAddButton").Click();
        FormDialog(cut);
        FormButton(cut, "AssessmentSaveButton").Click();

        var name = cut.WaitForElement("dialog .as-form-modal input.input", ChainTimeout);
        Assert.Equal("true", name.GetAttribute("aria-invalid"));
        var message = cut.Find("dialog .as-form-modal [role=alert]");
        Assert.Contains(message.Id!, name.GetAttribute("aria-describedby")!);
        Assert.Contains("AssessmentErrorName", message.TextContent);
        Assert.Equal(0, _server.Count("POST api/courses/7/assessments"));
    }

    [Fact]
    public void TickingAlreadyGraded_ShowsNoScoreErrorUntilTheFieldIsLeftOrSaved()
    {
        var cut = Open();

        ListButton(cut, "AssessmentAddButton").Click();
        var form = FormDialog(cut);
        form.QuerySelector("input[type=checkbox]")!.Change(true);

        Assert.Empty(cut.FindAll("dialog .as-form-modal [role=alert]"));
        Assert.Equal(4, cut.FindAll("dialog .as-form-modal input.input").Count);

        cut.FindAll("dialog .as-form-modal input.input")[2].Blur();
        Assert.NotEmpty(cut.FindAll("dialog .as-form-modal [role=alert]"));
    }

    [Fact]
    public void TickingAlreadyGraded_ThenSavingWithoutAScore_NamesTheScoreError()
    {
        var cut = Open();

        ListButton(cut, "AssessmentAddButton").Click();
        var form = FormDialog(cut);
        form.QuerySelector("input.input")!.Input("Exam");
        form.QuerySelectorAll("input.input")[1].Input("30");
        form.QuerySelector("input[type=checkbox]")!.Change(true);
        Assert.Empty(cut.FindAll("dialog .as-form-modal [role=alert]"));
        FormButton(cut, "AssessmentSaveButton").Click();

        cut.WaitForAssertion(() =>
        {
            Assert.Equal("true", cut.FindAll("dialog .as-form-modal input.input")[2].GetAttribute("aria-invalid"));
        }, ChainTimeout);
        Assert.Equal(0, _server.Count("POST api/courses/7/assessments"));
    }

    [Fact]
    public void TheModals_NeverOutgrowThePhoneScreen()
    {
        var css = File.ReadAllText(Path.Combine(RepoRoot(), "src", "StudyLife.Client", "wwwroot", "css", "setup.css"));
        Assert.Contains(".as-modal { max-width: min(40rem, 92vw); }", css);
        Assert.Contains(".as-form-modal { max-width: min(28rem, 92vw); }", css);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "StudyLife.sln"))) dir = dir.Parent;
        return dir!.FullName;
    }

    [Fact]
    public void AServerRefusal_IsShownOnItsField_WithoutClosingTheForm()
    {
        var cut = Open();
        _server.On("POST api/courses/7/assessments", _ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("""{"type":"assessment-invalid","errors":[{"code":"weight-too-large","field":"weight"}]}""", System.Text.Encoding.UTF8, "application/problem+json"),
        });

        ListButton(cut, "AssessmentAddButton").Click();
        FormDialog(cut).QuerySelector("input.input")!.Input("Exam");
        FormButton(cut, "AssessmentSaveButton").Click();

        cut.WaitForAssertion(() =>
        {
            var weight = cut.FindAll("dialog .as-form-modal input.input")[1];
            Assert.Equal("true", weight.GetAttribute("aria-invalid"));
        }, ChainTimeout);
    }

    [Fact]
    public void Editing_PrefillsTheForm_AndSavesWithAPut()
    {
        var cut = Open(Standard());
        _server.On("PUT api/courses/7/assessments/2", _ => Json(A(2, "Final exam", 60m, null, 1)));

        RowButton(cut, 1, Edit).Click();
        var form = FormDialog(cut);
        var name = form.QuerySelector("input.input")!;
        Assert.Equal("Exam", name.GetAttribute("value"));
        name.Input("Final exam");
        FormButton(cut, "AssessmentSaveButton").Click();

        cut.WaitForAssertion(() => Assert.Equal(1, _server.Count("PUT api/courses/7/assessments/2")), ChainTimeout);
        Assert.Contains("\"name\":\"Final exam\"", _server.Bodies.Last());
    }

    [Fact]
    public void TheForm_NamesItsFields_AndGroupsTheScoreUnderALegend()
    {
        var rows = new CourseAssessmentsDto { CourseId = CourseId, Groups = { G(9, "Quizzes", 20m, 0) } };
        var cut = Open(rows);

        ListButton(cut, "AssessmentAddButton").Click();
        var form = FormDialog(cut);

        foreach (var input in form.QuerySelectorAll("input.input, select.select"))
        {
            var id = input.GetAttribute("id");
            Assert.False(string.IsNullOrEmpty(id));
            Assert.NotNull(form.QuerySelector($"label[for='{id}']"));
        }
        Assert.Equal("AssessmentScoreLabel", form.QuerySelector("fieldset legend")!.TextContent.Trim());
        Assert.Contains("AssessmentGroupLabel", form.TextContent);
        var ids = cut.FindAll("[id]").Select(e => e.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }

    // ── Delete ──────────────────────────────────────────────────────────────

    [Fact]
    public void Deleting_AsksFirst_ThenDeletesAndReloads()
    {
        var cut = Open(Standard());
        _server.On("DELETE api/courses/7/assessments/2", _ =>
        {
            _rows.Assessments.RemoveAll(a => a.Id == 2);
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });

        RowButton(cut, 1, Delete).Click();
        Assert.Equal(0, _server.Count("DELETE api/courses/7/assessments/2"));
        cut.FindAll("dialog button.btn-danger").First(b => b.TextContent.Trim() == "AssessmentDeleteConfirm").Click();

        cut.WaitForAssertion(() => Assert.Single(Rows(cut)), ChainTimeout);
        Assert.Equal(1, _server.Count("DELETE api/courses/7/assessments/2"));
    }

    [Fact]
    public void Cancelling_TheDeleteDialog_KeepsTheAssessment()
    {
        var cut = Open(Standard());

        RowButton(cut, 0, Delete).Click();
        cut.FindAll("dialog button").First(b => b.TextContent.Trim() == "AssessmentCancelButton").Click();

        Assert.Equal(2, Rows(cut).Count);
        Assert.Equal(0, _server.Count("DELETE api/courses/7/assessments/1"));
    }

    private CourseAssessmentsDto WithGroup() => new()
    {
        CourseId = CourseId,
        Groups = { G(9, "Quizzes", 20m, 0) },
        Assessments = { A(1, "Quiz 1", 1m, 70m, 0, 9), A(2, "Exam", 80m, null, 0) },
    };

    [Fact]
    public void DeletingAGroupWithAssessments_OffersTheChoice_AndKeepingThemIsTheDefault()
    {
        var cut = Open(WithGroup());
        string? query = null;
        _server.On("DELETE api/courses/7/assessment-groups/9", request =>
        {
            query = request.RequestUri!.Query;
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });

        cut.Find("li.as-group .as-row-actions button:nth-of-type(4)").Click();
        var radios = cut.FindAll("dialog input[type=radio]");
        Assert.Equal(2, radios.Count);
        Assert.NotNull(radios[0].GetAttribute("checked"));
        Assert.Equal("AssessmentGroupDeleteChoice", cut.Find("dialog fieldset legend").TextContent.Trim());
        cut.FindAll("dialog button.btn-danger").First(b => b.TextContent.Trim() == "AssessmentDeleteConfirm").Click();

        cut.WaitForAssertion(() => Assert.Equal(1, _server.Count("DELETE api/courses/7/assessment-groups/9")), ChainTimeout);
        Assert.True(string.IsNullOrEmpty(query), query);
    }

    [Fact]
    public void DeletingAGroup_CanDeleteItsAssessmentsToo()
    {
        var cut = Open(WithGroup());
        string? query = null;
        _server.On("DELETE api/courses/7/assessment-groups/9", request =>
        {
            query = request.RequestUri!.Query;
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });

        cut.Find("li.as-group .as-row-actions button:nth-of-type(4)").Click();
        cut.FindAll("dialog input[type=radio]")[1].Change(true);
        cut.FindAll("dialog button.btn-danger").First(b => b.TextContent.Trim() == "AssessmentDeleteConfirm").Click();

        cut.WaitForAssertion(() => Assert.Equal("?deleteAssessments=true", query), ChainTimeout);
    }

    [Fact]
    public void DeletingAnEmptyGroup_HasNoChoiceToMake()
    {
        var cut = Open(new CourseAssessmentsDto { CourseId = CourseId, Groups = { G(9, "Empty", 1m, 0) } });

        cut.Find("li.as-group .as-row-actions button:nth-of-type(4)").Click();

        Assert.Empty(cut.FindAll("dialog input[type=radio]"));
    }

    // ── Reorder ─────────────────────────────────────────────────────────────

    [Fact]
    public void MovingDown_SwapsTheSortOrdersWithTwoPuts_AndAnnouncesThePosition()
    {
        var cut = Open(Standard());
        _server.On("PUT api/courses/7/assessments/1", _ => { _rows.Assessments.First(a => a.Id == 1).SortOrder = 1; return Json(A(1, "Quiz", 40m, 80m, 1)); });
        _server.On("PUT api/courses/7/assessments/2", _ => { _rows.Assessments.First(a => a.Id == 2).SortOrder = 0; return Json(A(2, "Exam", 60m, null, 0)); });

        RowButton(cut, 0, Down).Click();

        cut.WaitForAssertion(() => Assert.Contains("Exam", Rows(cut)[0].TextContent), ChainTimeout);
        Assert.Equal(1, _server.Count("PUT api/courses/7/assessments/1"));
        Assert.Equal(1, _server.Count("PUT api/courses/7/assessments/2"));
        Assert.Contains("\"sortOrder\":1", _server.Bodies[0] + _server.Bodies[1]);
        Assert.Contains("AssessmentMoved", cut.Find(".as-list .visually-hidden[role=status]").TextContent);
    }

    [Fact]
    public void TheMoveButtons_AreDisabledAtTheEdges_AndAreRealButtons()
    {
        var cut = Open(Standard());

        Assert.NotNull(RowButton(cut, 0, Up).GetAttribute("disabled"));
        Assert.Null(RowButton(cut, 0, Down).GetAttribute("disabled"));
        Assert.Null(RowButton(cut, 1, Up).GetAttribute("disabled"));
        Assert.NotNull(RowButton(cut, 1, Down).GetAttribute("disabled"));
        Assert.All(cut.FindAll("button.as-icon-btn"), b => Assert.False(string.IsNullOrWhiteSpace(b.GetAttribute("aria-label"))));
    }

    // ── The final grade that wins ───────────────────────────────────────────

    [Fact]
    public void AFinalGrade_IsSaidToWin_AndCanBeRemoved()
    {
        var cut = Open(Standard(), finalGrade: 2.0m, scheme: GradingPresets.Germany);

        Assert.Contains("AssessmentManualNotice", cut.Find(".as-final-grade").TextContent);
        cut.Find(".as-final-grade button").Click();
        cut.FindAll("dialog button.btn-danger").First(b => b.TextContent.Trim() == "AssessmentManualRemoveButton").Click();

        cut.WaitForAssertion(() => Assert.Equal(1, _removed), ChainTimeout);
    }

    [Fact]
    public void WithoutAFinalGrade_ThereIsNoNotice()
    {
        var cut = Open(Standard());

        Assert.Empty(cut.FindAll(".as-final-grade"));
    }

    [Fact]
    public void WhenTheFinalGradeIsRemoved_TheAssessmentsCountAtOnce()
    {
        var cut = Open(Standard(), finalGrade: 55m);
        Assert.Contains("AssessmentResultManual", cut.Find(".as-summary").TextContent);

        cut.Render(p => p.Add(c => c.FinalGrade, (decimal?)null));

        cut.WaitForAssertion(() => Assert.Contains("AssessmentResultProvisional", cut.Find(".as-summary").TextContent), ChainTimeout);
        Assert.Empty(cut.FindAll(".as-final-grade"));
    }

    // ── Projection ──────────────────────────────────────────────────────────

    [Theory]
    [InlineData("70", "AssessmentProjectionRequired")]
    [InlineData("30", "AssessmentProjectionSecured")]
    [InlineData("100", "AssessmentProjectionUnreachable")]
    public void TheProjection_AnswersInAPoliteLiveRegion(string target, string expectedKey)
    {
        var cut = Open(Standard());

        cut.Find(".as-target input").Input(target);

        var answer = cut.Find(".as-projection-answer");
        Assert.Equal("status", answer.GetAttribute("role"));
        Assert.Equal("polite", answer.GetAttribute("aria-live"));
        cut.WaitForAssertion(() => Assert.Contains(expectedKey, cut.Find(".as-projection-answer").TextContent), ChainTimeout);
    }

    [Fact]
    public void AnImpossibleTarget_IsAnErrorOnTheField()
    {
        var cut = Open(Standard());

        cut.Find(".as-target input").Input("250");

        var input = cut.Find(".as-target input");
        Assert.Equal("true", input.GetAttribute("aria-invalid"));
        var alert = cut.Find(".as-target [role=alert]");
        Assert.Contains(alert.Id!, input.GetAttribute("aria-describedby")!);
    }

    [Fact]
    public void WithEverythingGraded_TheProjectionSaysNothingIsOutstanding()
    {
        var cut = Open(new CourseAssessmentsDto { CourseId = CourseId, Assessments = { A(1, "Exam", 1m, 60m, 0) } });

        Assert.Contains("AssessmentProjectionNothing", cut.Find(".as-projection").TextContent);
    }

    [Fact]
    public void WithAFinalGrade_TheProjectionPointsToRemovingIt()
    {
        var cut = Open(Standard(), finalGrade: 55m);

        Assert.Contains("AssessmentProjectionManual", cut.Find(".as-projection").TextContent);
        Assert.Empty(cut.FindAll(".as-target input"));
    }

    // ── Read-only (the demo) ────────────────────────────────────────────────

    [Fact]
    public void OnTheDemo_TheDataIsShownReadOnly_WithANoteAndNoButtons()
    {
        var cut = Open(Standard(), demo: true);

        Assert.Equal(2, Rows(cut).Count);
        Assert.Contains("AssessmentReadOnlyNote", cut.Markup);
        Assert.Empty(cut.FindAll(".as-list button"));
        Assert.Empty(cut.FindAll("button.as-icon-btn"));
        Assert.NotNull(cut.Find(".as-projection"));
    }

    [Fact]
    public void OnTheDemo_AFinalGradeCannotBeRemoved()
    {
        var cut = Open(Standard(), demo: true, finalGrade: 55m);

        Assert.Contains("AssessmentManualNotice", cut.Find(".as-final-grade").TextContent);
        Assert.Empty(cut.FindAll(".as-final-grade button"));
    }

    [Fact]
    public void AWriteTheServerBlocks_TurnsTheDialogReadOnly_InsteadOfFailingAgain()
    {
        var cut = Open(Standard());
        _server.On("DELETE api/courses/7/assessments/1", _ => new HttpResponseMessage(HttpStatusCode.Forbidden));

        RowButton(cut, 0, Delete).Click();
        cut.FindAll("dialog button.btn-danger").First(b => b.TextContent.Trim() == "AssessmentDeleteConfirm").Click();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("button.as-icon-btn")), ChainTimeout);
        Assert.Contains("AssessmentReadOnlyNote", cut.Markup);
    }

    // ── Styles ──────────────────────────────────────────────────────────────

    [Fact]
    public void TheEditorStyles_UseThemeVariablesOnly_AndDoNotAnimate()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "StudyLife.sln"))) dir = dir.Parent;
        var css = File.ReadAllText(Path.Combine(dir!.FullName, "src", "StudyLife.Client", "wwwroot", "css", "setup.css"));
        var start = css.IndexOf("/* ── Assessment editor", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var block = css[start..];

        Assert.DoesNotMatch(new Regex(@"#[0-9a-fA-F]{3,8}\b|rgba?\(|hsla?\("), block);
        Assert.DoesNotMatch(new Regex(@"\btransition\b|\banimation\b|@keyframes"), block);
    }
}
