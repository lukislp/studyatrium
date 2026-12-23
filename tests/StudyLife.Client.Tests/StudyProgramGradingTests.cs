// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AngleSharp.Dom;
using Bunit;
using StudyLife.Client.Components.Setup;
using StudyLife.Shared;
using StudyLife.Shared.Grading;

namespace StudyLife.Client.Tests;

/// <summary>The grading scheme in the programme dialogs: the create flow and the edit flow both carry it, an
/// untouched scheme is not sent, a customised one is, the course override is "like the programme" unless
/// changed, and the server's coded refusals land next to their field. Texts render as keys.</summary>
public class StudyProgramGradingTests : ConsentBunitTest
{
    private const int ProgramId = 7;
    private const string StructureRoute = "GET api/studyprograms/7/structure";
    private const string UpdateRoute = "PUT api/studyprograms/7";

    private readonly ScriptedServer _server = new();
    private bool _saved;
    private bool _created;

    private static StudyProgramStructureDto Structure(GradingScheme? scheme = null, CourseScaleOverride? scale = null, PassRule? rule = null) => new()
    {
        Id = ProgramId,
        Name = "Mine",
        Version = 4,
        GradingScheme = scheme ?? GradingPresets.Germany,
        Courses =
        [
            new() { Id = 100001, Semester = 1, Name = "Analysis", Code = "A1", Color = "#112233", Icon = "∫", Ects = 5, ScaleOverride = scale, PassRuleOverride = rule },
            new() { Id = 100002, Semester = 1, Name = "Algebra", Code = "A2", Color = "#112233", Icon = "∫", Ects = 5 },
        ],
    };

    private IRenderedComponent<EditStudyProgramModal> RenderEdit(StudyProgramStructureDto? structure = null)
    {
        _server.OnJson(StructureRoute, structure ?? Structure());
        _server.OnJson(UpdateRoute, Structure());
        AiConsentFixtures.Register(Ctx, _server);
        var cut = Render<EditStudyProgramModal>(p => p
            .Add(c => c.ProgramId, ProgramId)
            .Add(c => c.OnSaved, (StudyProgramStructureDto _) => _saved = true));
        cut.WaitForElement(".apm-section", ChainTimeout);
        return cut;
    }

    private IRenderedComponent<AddStudyProgramModal> RenderAdd()
    {
        _server.On("POST api/studyprograms", _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new StudyProgramSummaryDto { Id = 9, Name = "Created" }),
        });
        AiConsentFixtures.Register(Ctx, _server);
        return Render<AddStudyProgramModal>(p => p.Add(c => c.OnCreated, (StudyProgramSummaryDto _) => _created = true));
    }

    private static IElement GradingField(IRenderedComponent<EditStudyProgramModal> cut, string labelKey)
    {
        var label = cut.FindAll(".grading-section .grading-panel label").First(l => l.TextContent.Trim() == labelKey);
        return cut.Find("#" + label.GetAttribute("for"));
    }

    private static IElement GradingField(IRenderedComponent<AddStudyProgramModal> cut, string labelKey)
    {
        var label = cut.FindAll(".grading-section .grading-panel label").First(l => l.TextContent.Trim() == labelKey);
        return cut.Find("#" + label.GetAttribute("for"));
    }

    private JsonElement SentBody(int index = 0) => JsonDocument.Parse(_server.Bodies[index]).RootElement.Clone();

    private static void OpenCourse(IRenderedComponent<EditStudyProgramModal> cut, string name) =>
        cut.FindAll(".apm-course-item").Single(i => i.QuerySelector(".apm-course-name")!.TextContent == name)
            .QuerySelector(".apm-course-edit")!.Click();

    private static IElement CourseField(IRenderedComponent<EditStudyProgramModal> cut, string labelKey)
    {
        var label = cut.FindAll(".apm-course-edit-panel .course-grading label").First(l => l.TextContent.Trim() == labelKey);
        return cut.Find("#" + label.GetAttribute("for"));
    }

    // ── Create flow ──────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void ANewProgramme_ShowsTheGermanySchemeCollapsed()
    {
        var cut = RenderAdd();

        Assert.Equal("false", cut.Find(".grading-toggle").GetAttribute("aria-expanded"));
        Assert.NotNull(cut.Find(".grading-panel").GetAttribute("hidden"));
        Assert.Contains("GradingScaleGerman", cut.Find(".grading-preview").TextContent);
        Assert.Equal(GradingPresets.GermanyId, GradingField(cut, "GradingPresetLabel").GetAttribute("value"));
    }

    [Fact]
    public async Task ANewProgrammeWithTheDefaultScheme_SendsNone_SoTheServerStoresNothing()
    {
        var cut = RenderAdd();
        cut.Find("input[maxlength]").Input("Mine");
        cut.Find(".apm-course-form input.input").Input("Analysis");
        cut.Find(".apm-course-form-actions .btn-secondary").Click();

        cut.Find(".modal-footer .btn-primary").Click();
        await cut.WaitForAssertionAsync(() => Assert.True(_created), ChainTimeout);

        Assert.Equal(JsonValueKind.Null, SentBody().GetProperty("gradingScheme").ValueKind);
    }

    [Fact]
    public async Task ANewProgramme_CanBeGivenACustomScheme_BeforeItIsCreated()
    {
        var cut = RenderAdd();
        cut.Find("input[maxlength]").Input("Mine");
        cut.Find(".apm-course-form input.input").Input("Analysis");
        cut.Find(".apm-course-form-actions .btn-secondary").Click();
        cut.Find(".grading-toggle").Click();
        GradingField(cut, "GradingScaleKindLabel").Change("Percentage");
        GradingField(cut, "GradingPassMarkLabel").Change("40");
        GradingField(cut, "GradingRoundingLabel").Change("HalfUp");

        cut.Find(".modal-footer .btn-primary").Click();
        await cut.WaitForAssertionAsync(() => Assert.True(_created), ChainTimeout);

        var scheme = SentBody().GetProperty("gradingScheme");
        Assert.Equal("percentage", scheme.GetProperty("scale").GetProperty("kind").GetString());
        Assert.Equal(40m, scheme.GetProperty("passMark").GetDecimal());
        Assert.Equal("half_up", scheme.GetProperty("rounding").GetProperty("mode").GetString());
        Assert.Equal("average_only", scheme.GetProperty("passRule").GetString());
    }

    [Fact]
    public void ABrokenSchemeInTheCreateFlow_IsShownAtItsField_AndNothingIsSent()
    {
        var cut = RenderAdd();
        cut.Find("input[maxlength]").Input("Mine");
        cut.Find(".apm-course-form input.input").Input("Analysis");
        cut.Find(".apm-course-form-actions .btn-secondary").Click();
        cut.Find(".grading-toggle").Click();
        GradingField(cut, "GradingScaleKindLabel").Change("Points");
        GradingField(cut, "GradingPassMarkLabel").Change("99");

        cut.Find(".modal-footer .btn-primary").Click();

        Assert.Contains("GradingErrorPassMarkOutside", cut.Find(".grading-panel").TextContent);
        Assert.Equal(0, _server.Count("POST api/studyprograms"));
    }

    [Fact]
    public void TheCreateFlow_OffersNoGradingPerCourse_TheCreateRequestHasNone()
    {
        var cut = RenderAdd();
        cut.Find(".apm-course-form input.input").Input("Analysis");
        cut.Find(".apm-course-form-actions .btn-secondary").Click();

        cut.Find(".apm-course-edit").Click();

        Assert.Empty(cut.FindAll(".course-grading"));
    }

    [Fact]
    public async Task AServerRefusalOfTheScheme_InTheCreateFlow_IsShownAtItsField()
    {
        var cut = RenderAdd();
        _server.On("POST api/studyprograms", _ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("""{"type":"grading-scheme-invalid","status":400,"errors":[{"code":"pass-mark-outside-scale","field":"gradingScheme.passMark"}]}""",
                System.Text.Encoding.UTF8, "application/problem+json"),
        });
        cut.Find("input[maxlength]").Input("Mine");
        cut.Find(".apm-course-form input.input").Input("Analysis");
        cut.Find(".apm-course-form-actions .btn-secondary").Click();

        cut.Find(".modal-footer .btn-primary").Click();

        await cut.WaitForAssertionAsync(() => Assert.Contains("GradingErrorPassMarkOutside", cut.Markup), ChainTimeout);
        Assert.Null(cut.Find(".grading-panel").GetAttribute("hidden"));
        Assert.DoesNotContain("ProgramErrorCreateFailed", cut.Markup);
    }

    // ── Edit flow ────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void AProgrammeWithoutAStoredScheme_ShowsGermany()
    {
        var cut = RenderEdit();

        Assert.Contains("GradingScaleGerman", cut.Find(".grading-preview").TextContent);
        Assert.Equal("GermanGrade", GradingField(cut, "GradingScaleKindLabel").GetAttribute("value"));
        Assert.Equal("4.0", GradingField(cut, "GradingPassMarkLabel").GetAttribute("value"));
    }

    [Fact]
    public async Task SavingWithoutTouchingTheScheme_DoesNotSendIt_AbsentMeansUnchanged()
    {
        var cut = RenderEdit();
        cut.Find("input[maxlength='100']").Input("Renamed");

        cut.Find(".modal-footer .btn-primary").Click();
        await cut.WaitForAssertionAsync(() => Assert.True(_saved), ChainTimeout);

        var body = SentBody();
        Assert.Equal(JsonValueKind.Null, body.GetProperty("gradingScheme").ValueKind);
        Assert.All(body.GetProperty("courses").EnumerateArray(), c =>
        {
            Assert.Equal(JsonValueKind.Null, c.GetProperty("scaleOverride").ValueKind);
            Assert.Equal(JsonValueKind.Null, c.GetProperty("passRuleOverride").ValueKind);
            Assert.False(c.GetProperty("clearGradingOverride").GetBoolean());
        });
    }

    private static IElement AddButton(IRenderedComponent<EditStudyProgramModal> cut, string labelKey) =>
        cut.FindAll(".grading-add").First(b => b.TextContent.Contains(labelKey));

    [Fact]
    public void ANewBand_ShowsNoErrorUntilItsNameIsLeft_ThenNamesTheMissingName()
    {
        var cut = RenderEdit();
        cut.Find(".grading-toggle").Click();

        AddButton(cut, "GradingBandAddButton").Click();

        Assert.Empty(cut.FindAll(".grading-item .apm-error"));
        Assert.Null(cut.Find(".grading-item input[maxlength]").GetAttribute("aria-invalid"));

        cut.Find(".grading-item input[maxlength]").Blur();

        Assert.Equal("GradingErrorBandName", cut.Find(".grading-item .apm-error").TextContent.Trim());
    }

    [Fact]
    public void ANewBand_ThatIsTypedIntoAndEmptiedAgain_NamesTheMissingName()
    {
        var cut = RenderEdit();
        cut.Find(".grading-toggle").Click();
        AddButton(cut, "GradingBandAddButton").Click();

        var name = cut.Find(".grading-item input[maxlength]");
        name.Input("Good");
        Assert.Empty(cut.FindAll(".grading-item .apm-error"));
        name.Input("");

        Assert.Equal("GradingErrorBandName", cut.Find(".grading-item .apm-error").TextContent.Trim());
    }

    [Fact]
    public void SavingWithANewBandWithoutAName_IsBlocked_ShowsTheError_AndThenValidatesLive()
    {
        var cut = RenderEdit();
        cut.Find(".grading-toggle").Click();
        AddButton(cut, "GradingBandAddButton").Click();

        cut.Find(".modal-footer .btn-primary").Click();

        Assert.Equal(0, _server.Count(UpdateRoute));
        Assert.Equal("GradingErrorBandName", cut.Find(".grading-item .apm-error").TextContent.Trim());

        cut.Find(".grading-item input[maxlength]").Input("Good");
        cut.Find(".grading-item input[type=number]").Change("1");

        Assert.DoesNotContain("GradingErrorBandName", cut.Markup);
    }

    [Fact]
    public void ANewSemesterRange_AndASecondOne_ShowNoErrorBeforeTheUserTouchesThem()
    {
        var cut = RenderEdit();
        cut.Find(".grading-toggle").Click();

        AddButton(cut, "GradingWeightAddButton").Click();
        AddButton(cut, "GradingWeightAddButton").Click();

        Assert.Equal(2, cut.FindAll(".grading-item").Count);
        Assert.Empty(cut.FindAll(".grading-item .apm-error"));
    }

    [Fact]
    public async Task ACustomisedScheme_IsSentOnSave()
    {
        var cut = RenderEdit();
        cut.Find(".grading-toggle").Click();
        GradingField(cut, "GradingPassRuleLabel").Change("EveryAssessment");
        cut.Find(".grading-add").Click();

        cut.Find(".modal-footer .btn-primary").Click();
        await cut.WaitForAssertionAsync(() => Assert.True(_saved), ChainTimeout);

        var scheme = SentBody().GetProperty("gradingScheme");
        Assert.Equal("every_assessment", scheme.GetProperty("passRule").GetString());
        var weights = scheme.GetProperty("aggregation").GetProperty("periodWeights").EnumerateArray().ToList();
        Assert.Single(weights);
        Assert.Equal(1, weights[0].GetProperty("firstSemester").GetInt32());
    }

    [Fact]
    public void AStoredScheme_IsLoadedIntoTheForm_AndShownAsCustom()
    {
        var stored = new GradingScheme(GradeScale.Percentage, 40m, GradeRounding.HalfUp(1), PassRule.AverageOnly,
            GradeAggregation.CreditWeightedBy(new SemesterWeight(1, 2, 1m), new SemesterWeight(3, 6, 2m)), [new ClassificationBand(70m, "first")]);
        var cut = RenderEdit(Structure(stored));

        Assert.Equal("Percentage", GradingField(cut, "GradingScaleKindLabel").GetAttribute("value"));
        Assert.Equal("40", GradingField(cut, "GradingPassMarkLabel").GetAttribute("value"));
        Assert.Equal(2, cut.FindAll(".grading-item").Count(i => i.QuerySelector("[id$='-first']") != null));
        Assert.Single(cut.FindAll(".grading-item"), i => i.QuerySelector("[id$='-name']") != null);
        Assert.Single(cut.FindAll(".grading-panel option[disabled]"));
    }

    [Fact]
    public async Task ASchemeTheServerRefuses_ShowsItsCodedErrorAtTheField_AndKeepsTheDialogOpen()
    {
        var cut = RenderEdit();
        _server.On(UpdateRoute, _ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("""{"type":"grading-scheme-invalid","errors":[{"code":"pass-mark-equals-best","field":"gradingScheme.passMark"}]}""",
                System.Text.Encoding.UTF8, "application/problem+json"),
        });
        cut.Find(".grading-toggle").Click();
        GradingField(cut, "GradingPassRuleLabel").Change("EveryAssessment");

        cut.Find(".modal-footer .btn-primary").Click();

        await cut.WaitForAssertionAsync(() => Assert.Contains("GradingErrorPassMarkBest", cut.Markup), ChainTimeout);
        Assert.False(_saved);
        Assert.DoesNotContain("ProgramErrorSaveFailed", cut.Markup);
        var passMark = GradingField(cut, "GradingPassMarkLabel");
        Assert.Equal("true", passMark.GetAttribute("aria-invalid"));
    }

    [Fact]
    public async Task TheFinalGradesRefusal_IsShownOnTheScheme_WithItsOwnMessage()
    {
        var cut = RenderEdit();
        _server.On(UpdateRoute, _ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("""{"type":"assessment-scores-out-of-scale","errors":[{"code":"final-grade-out-of-scale","field":"courses.100001"}]}""",
                System.Text.Encoding.UTF8, "application/problem+json"),
        });
        cut.Find(".grading-toggle").Click();
        GradingField(cut, "GradingScaleKindLabel").Change("Percentage");

        cut.Find(".modal-footer .btn-primary").Click();

        await cut.WaitForAssertionAsync(() => Assert.Contains("GradingErrorFinalGradesOutOfScale", cut.Markup), ChainTimeout);
        Assert.DoesNotContain("GradingErrorScoresOutOfScale", cut.Markup);
        Assert.DoesNotContain("ProgramErrorSaveFailed", cut.Markup);
    }

    [Fact]
    public async Task TheScoresRefusal_IsShownOnTheScheme()
    {
        var cut = RenderEdit();
        _server.On(UpdateRoute, _ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("""{"type":"assessment-scores-out-of-scale","errors":[{"code":"missing-value","field":"courses.100001"}]}""",
                System.Text.Encoding.UTF8, "application/problem+json"),
        });
        cut.Find(".grading-toggle").Click();
        GradingField(cut, "GradingScaleKindLabel").Change("Percentage");

        cut.Find(".modal-footer .btn-primary").Click();

        await cut.WaitForAssertionAsync(() => Assert.Contains("GradingErrorScoresOutOfScale", cut.Markup), ChainTimeout);
        Assert.DoesNotContain("ProgramErrorSaveFailed", cut.Markup);
    }

    [Fact]
    public async Task AnOtherRefusal_KeepsTheGenericSaveMessage()
    {
        var cut = RenderEdit();
        _server.On(UpdateRoute, _ => new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("Name is required") });

        cut.Find(".modal-footer .btn-primary").Click();

        await cut.WaitForAssertionAsync(() => Assert.Contains("ProgramErrorSaveFailed", cut.Markup), ChainTimeout);
    }

    // ── Per-course override ──────────────────────────────────────────────────────────────────────

    [Fact]
    public void ACourseWithoutAnOverride_IsLikeTheProgramme()
    {
        var cut = RenderEdit();

        OpenCourse(cut, "Analysis");

        Assert.Equal("GradingCourseLikeProgramme", cut.Find(".course-grading .grading-preview").TextContent.Trim());
        Assert.Equal("", CourseField(cut, "GradingScaleKindLabel").GetAttribute("value"));
        Assert.Equal("", CourseField(cut, "GradingPassRuleLabel").GetAttribute("value"));
        Assert.Equal("fieldset", cut.Find(".course-grading").TagName.ToLowerInvariant());
        Assert.Equal("GradingCourseTitle", cut.Find(".course-grading > legend").TextContent.Trim());
    }

    [Fact]
    public async Task AnOwnScaleForACourse_IsSentOnThatCourseOnly()
    {
        var cut = RenderEdit();
        OpenCourse(cut, "Analysis");
        CourseField(cut, "GradingScaleKindLabel").Change("Percentage");
        CourseField(cut, "GradingPassMarkLabel").Change("45");

        cut.Find(".modal-footer .btn-primary").Click();
        await cut.WaitForAssertionAsync(() => Assert.True(_saved), ChainTimeout);

        var courses = SentBody().GetProperty("courses").EnumerateArray().ToList();
        var analysis = courses.Single(c => c.GetProperty("id").GetInt32() == 100001);
        Assert.Equal("percentage", analysis.GetProperty("scaleOverride").GetProperty("scale").GetProperty("kind").GetString());
        Assert.Equal(45m, analysis.GetProperty("scaleOverride").GetProperty("passMark").GetDecimal());
        Assert.False(analysis.GetProperty("clearGradingOverride").GetBoolean());
        var algebra = courses.Single(c => c.GetProperty("id").GetInt32() == 100002);
        Assert.Equal(JsonValueKind.Null, algebra.GetProperty("scaleOverride").ValueKind);
    }

    [Fact]
    public async Task GoingBackToLikeTheProgramme_ClearsTheOverrideTheCourseHad()
    {
        var cut = RenderEdit(Structure(scale: new CourseScaleOverride(GradeScale.Percentage, 40m), rule: PassRule.EveryAssessment));
        OpenCourse(cut, "Analysis");
        Assert.Contains("GradingScaleKindLabel", cut.Find(".course-grading").TextContent);
        CourseField(cut, "GradingScaleKindLabel").Change("");
        CourseField(cut, "GradingPassRuleLabel").Change("");

        cut.Find(".modal-footer .btn-primary").Click();
        await cut.WaitForAssertionAsync(() => Assert.True(_saved), ChainTimeout);

        var analysis = SentBody().GetProperty("courses").EnumerateArray().Single(c => c.GetProperty("id").GetInt32() == 100001);
        Assert.True(analysis.GetProperty("clearGradingOverride").GetBoolean());
        Assert.Equal(JsonValueKind.Null, analysis.GetProperty("scaleOverride").ValueKind);
        Assert.Equal(JsonValueKind.Null, analysis.GetProperty("passRuleOverride").ValueKind);
    }

    [Fact]
    public async Task AnOverrideNobodyTouched_IsNotSentAgain()
    {
        var cut = RenderEdit(Structure(scale: new CourseScaleOverride(GradeScale.Percentage, 40m), rule: PassRule.EveryAssessment));
        cut.Find("input[maxlength='100']").Input("Renamed");

        cut.Find(".modal-footer .btn-primary").Click();
        await cut.WaitForAssertionAsync(() => Assert.True(_saved), ChainTimeout);

        var analysis = SentBody().GetProperty("courses").EnumerateArray().Single(c => c.GetProperty("id").GetInt32() == 100001);
        Assert.Equal(JsonValueKind.Null, analysis.GetProperty("scaleOverride").ValueKind);
        Assert.Equal(JsonValueKind.Null, analysis.GetProperty("passRuleOverride").ValueKind);
        Assert.False(analysis.GetProperty("clearGradingOverride").GetBoolean());
    }

    [Fact]
    public void ABrokenCourseOverride_IsShownAtTheCourse_AndOpensIt()
    {
        var cut = RenderEdit();
        OpenCourse(cut, "Analysis");
        CourseField(cut, "GradingScaleKindLabel").Change("Points");
        CourseField(cut, "GradingScaleMaxLabel").Change("0");
        // close the course again, then save: the course opens by itself next to its error
        cut.FindAll(".apm-course-item").First().QuerySelector(".apm-course-edit")!.Click();
        Assert.Empty(cut.FindAll(".apm-course-edit-panel"));

        cut.Find(".modal-footer .btn-primary").Click();

        Assert.Single(cut.FindAll(".apm-course-edit-panel"));
        Assert.Contains("GradingErrorScaleRange", cut.Find(".course-grading").TextContent);
        Assert.Equal(0, _server.Count(UpdateRoute));
    }

    [Fact]
    public void TheCourseFields_AreLabelled_AndTheGroupHasALegend()
    {
        var cut = RenderEdit(Structure(scale: new CourseScaleOverride(GradeScale.Points(0m, 15m, true), 5m)));
        OpenCourse(cut, "Analysis");

        foreach (var control in cut.FindAll(".course-grading input, .course-grading select"))
        {
            var named = control.Id is { Length: > 0 } id && cut.FindAll($"label[for='{id}']").Count > 0 || control.Closest("label") != null;
            Assert.True(named, control.OuterHtml);
        }
    }
}
