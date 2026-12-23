// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using AngleSharp.Dom;
using Bunit;
using StudyLife.Client.Components.Setup;
using StudyLife.Client.Models;
using StudyLife.Shared.Grading;

namespace StudyLife.Client.Tests;

/// <summary>The grading scheme editor of a programme on its own: collapsed behind a summary row, the preset
/// picker, only the fields of the chosen scale, errors next to their field, and the semantics a screen reader
/// needs. Texts render as their keys (see AiConsentFixtures.Register).</summary>
public class GradingSchemeEditorTests : ConsentBunitTest
{
    private int _changes;

    private IRenderedComponent<GradingSchemeEditor> RenderEditor(GradingSchemeForm? form = null, IReadOnlyList<GradingSchemeError>? errors = null, bool scoresOutOfScale = false, bool finalGradesOutOfScale = false)
    {
        AiConsentFixtures.Register(Ctx, new ScriptedServer());
        return Render<GradingSchemeEditor>(p => p
            .Add(c => c.Form, form ?? GradingSchemeForm.Germany())
            .Add(c => c.Errors, errors)
            .Add(c => c.ScoresOutOfScale, scoresOutOfScale)
            .Add(c => c.FinalGradesOutOfScale, finalGradesOutOfScale)
            .Add(c => c.OnChanged, () => _changes++));
    }

    private static IElement Panel(IRenderedComponent<GradingSchemeEditor> cut) => cut.Find(".grading-panel");

    private static IElement Toggle(IRenderedComponent<GradingSchemeEditor> cut) => cut.Find(".grading-toggle");

    private static IElement Open(IRenderedComponent<GradingSchemeEditor> cut)
    {
        Toggle(cut).Click();
        return Panel(cut);
    }

    private static IElement FieldByLabel(IRenderedComponent<GradingSchemeEditor> cut, string labelKey)
    {
        var label = cut.FindAll(".grading-panel label").First(l => l.TextContent.Trim() == labelKey);
        return cut.Find("#" + label.GetAttribute("for"));
    }

    [Fact]
    public void ByDefault_OnlyASummaryRowAndAButtonAreShown_ThePanelIsCollapsed()
    {
        var cut = RenderEditor();

        Assert.Equal("GradingCustomiseButton", Toggle(cut).TextContent.Trim());
        Assert.Equal("false", Toggle(cut).GetAttribute("aria-expanded"));
        Assert.NotNull(Panel(cut).GetAttribute("hidden"));
        Assert.Equal(Panel(cut).Id, Toggle(cut).GetAttribute("aria-controls"));
        Assert.Contains("GradingPreviewRoundNone", cut.Find(".grading-preview").TextContent);
        Assert.Contains("GradingPreviewWeightEcts", cut.Find(".grading-preview").TextContent);
    }

    [Fact]
    public void TheSummary_NamesTheRow_TheButtonIsDescribedByThePreview_AndTheGroupHasAName()
    {
        var cut = RenderEditor();

        var group = cut.Find(".grading-section");
        Assert.Equal("group", group.GetAttribute("role"));
        Assert.Equal("GradingTitle", cut.Find("#" + group.GetAttribute("aria-labelledby")).TextContent.Trim());
        Assert.Equal(cut.Find(".grading-preview").Id, Toggle(cut).GetAttribute("aria-describedby"));
    }

    [Fact]
    public void Customise_OpensThePanel_FocusGoesInside_AndDoneClosesItAndFocusReturnsToTheButton()
    {
        var cut = RenderEditor();

        Toggle(cut).Click();

        Assert.Equal("true", Toggle(cut).GetAttribute("aria-expanded"));
        Assert.Null(Panel(cut).GetAttribute("hidden"));
        Assert.Equal("GradingDoneButton", Toggle(cut).TextContent.Trim());
        Ctx.JSInterop.VerifyFocusAsyncInvoke();

        Toggle(cut).Click();

        Assert.Equal("false", Toggle(cut).GetAttribute("aria-expanded"));
        Assert.NotNull(Panel(cut).GetAttribute("hidden"));
        Assert.Equal(2, Ctx.JSInterop.Invocations.Count(i => i.Identifier == "Blazor._internal.domWrapper.focus"));
    }

    [Fact]
    public void ThePresetPicker_ListsEveryPreset_AndFollowsTheForm()
    {
        var cut = RenderEditor();
        Open(cut);

        var picker = FieldByLabel(cut, "GradingPresetLabel");
        Assert.Equal(GradingPresets.All.Select(p => p.Id), picker.QuerySelectorAll("option").Select(o => o.GetAttribute("value")));
        Assert.Empty(picker.QuerySelectorAll("option[disabled]")); // Germany is the current scheme: no "custom" entry

        FieldByLabel(cut, "GradingScaleKindLabel").Change("Percentage");

        picker = FieldByLabel(cut, "GradingPresetLabel");
        var custom = Assert.Single(picker.QuerySelectorAll("option[disabled]"));
        Assert.Equal("GradingPresetCustom", custom.TextContent);
    }

    [Fact]
    public void PickingThePreset_ReplacesACustomisedSchemeWithIt()
    {
        var form = GradingSchemeForm.FromScheme(new GradingScheme(GradeScale.Percentage, 40m, GradeRounding.HalfUp(1), PassRule.EveryAssessment,
            GradeAggregation.CreditWeightedBy(new SemesterWeight(1, 2, 1m)), []));
        var cut = RenderEditor(form);
        Open(cut);

        FieldByLabel(cut, "GradingPresetLabel").Change(GradingPresets.GermanyId);

        Assert.Equal(GradingPresets.GermanyId, form.MatchingPresetId);
        Assert.True(_changes > 0);
        Assert.Contains("GradingPreviewRoundNone", cut.Find(".grading-preview").TextContent);
    }

    [Fact]
    public void OnlyTheFieldsOfTheChosenScaleAreShown()
    {
        var cut = RenderEditor();
        Open(cut);
        string[] Labels() => cut.FindAll(".grading-panel label").Select(l => l.TextContent.Trim()).ToArray();

        Assert.Contains("GradingPassMarkLabel", Labels());
        Assert.DoesNotContain("GradingScaleMinLabel", Labels());

        FieldByLabel(cut, "GradingScaleKindLabel").Change("Points");
        Assert.Contains("GradingScaleMinLabel", Labels());
        Assert.Contains("GradingScaleMaxLabel", Labels());
        Assert.Contains("GradingScaleHigherIsBetter", cut.Find(".grading-check").TextContent);
        Assert.Contains("GradingPassMarkLabel", Labels());

        FieldByLabel(cut, "GradingScaleKindLabel").Change("PassFail");
        Assert.DoesNotContain("GradingPassMarkLabel", Labels());
        Assert.DoesNotContain("GradingScaleMinLabel", Labels());
        Assert.DoesNotContain("GradingBandsLegend", cut.FindAll("legend").Select(l => l.TextContent)); // bands need a scale to order by

        FieldByLabel(cut, "GradingScaleKindLabel").Change("Percentage");
        Assert.Contains("GradingPassMarkLabel", Labels());
        Assert.Contains("GradingBandsLegend", cut.FindAll("legend").Select(l => l.TextContent));
    }

    [Fact]
    public void Rounding_ShowsDecimalsOnlyWhenItRounds()
    {
        var cut = RenderEditor();
        Open(cut);
        Assert.DoesNotContain(cut.FindAll(".grading-panel label"), l => l.TextContent.Trim() == "GradingDecimalsLabel");

        FieldByLabel(cut, "GradingRoundingLabel").Change("HalfUp");

        Assert.Equal("1", FieldByLabel(cut, "GradingDecimalsLabel").GetAttribute("value"));
        Assert.Contains("GradingPreviewRoundHalfUp", cut.Find(".grading-preview").TextContent);
    }

    [Fact]
    public void EditingTheSchemeChangesTheForm_AndThePreviewFollows()
    {
        var form = GradingSchemeForm.Germany();
        var cut = RenderEditor(form);
        Open(cut);

        FieldByLabel(cut, "GradingPassRuleLabel").Change("EveryAssessment");
        cut.Find(".grading-add").Click(); // add a weight range

        Assert.Equal(PassRule.EveryAssessment, form.PassRule);
        Assert.Single(form.Weights);
        Assert.Contains("GradingPreviewEveryAssessment", cut.Find(".grading-preview").TextContent);
        Assert.Contains("GradingPreviewWeightEctsSemester", cut.Find(".grading-preview").TextContent);
        Assert.Equal(2, _changes);
    }

    [Fact]
    public void AWeightRow_CanBeRemoved_AndFocusStaysInTheEditor()
    {
        var form = GradingSchemeForm.Germany();
        var cut = RenderEditor(form);
        Open(cut);
        cut.Find(".grading-add").Click();
        Assert.Single(cut.FindAll(".grading-item"));
        var focusesBefore = Ctx.JSInterop.Invocations.Count(i => i.Identifier == "Blazor._internal.domWrapper.focus");

        cut.Find(".grading-item .cm-delete").Click();

        Assert.Empty(cut.FindAll(".grading-item"));
        Assert.Empty(form.Weights);
        Assert.Equal(focusesBefore + 1, Ctx.JSInterop.Invocations.Count(i => i.Identifier == "Blazor._internal.domWrapper.focus"));
    }

    [Fact]
    public void Errors_OpenThePanel_StandNextToTheirField_AndAreLinkedToIt()
    {
        var form = GradingSchemeForm.FromScheme(new GradingScheme(GradeScale.Percentage, 40m, GradeRounding.None, PassRule.AverageOnly, GradeAggregation.CreditWeighted, []));
        var cut = RenderEditor(form, [new GradingSchemeError(GradingSchemeErrorCode.PassMarkOutsideScale, "passMark")]);

        Assert.Null(Panel(cut).GetAttribute("hidden")); // a failed save opens what is wrong
        var passMark = FieldByLabel(cut, "GradingPassMarkLabel");
        Assert.Equal("true", passMark.GetAttribute("aria-invalid"));
        var message = cut.Find("#" + passMark.GetAttribute("aria-describedby"));
        Assert.Equal("GradingErrorPassMarkOutside", message.TextContent.Trim());
        Assert.Equal("alert", message.GetAttribute("role"));
        Assert.Empty(cut.FindAll(".grading-panel > .apm-error")); // nothing left over at the top
    }

    [Fact]
    public void AnErrorNoFieldShows_IsListedAtTheTopOfThePanel()
    {
        var cut = RenderEditor(errors: [new GradingSchemeError(GradingSchemeErrorCode.UnknownValue, "somethingElse")]);

        Assert.Equal("GradingErrorInvalid", cut.Find(".grading-panel > .apm-error").TextContent.Trim());
    }

    [Fact]
    public void ARowError_IsLinkedFromEveryInputOfTheRow()
    {
        var form = GradingSchemeForm.Germany();
        form.AddWeight();
        form.AddWeight().FirstSemester = 1;
        var cut = RenderEditor(form, form.Validate());

        var row = cut.FindAll(".grading-item")[1];
        var message = row.QuerySelector(".apm-error")!;
        Assert.Equal("GradingErrorWeightOverlap", message.TextContent.Trim());
        Assert.All(row.QuerySelectorAll("input"), input =>
        {
            Assert.Equal(message.Id, input.GetAttribute("aria-describedby"));
            Assert.Equal("true", input.GetAttribute("aria-invalid"));
        });
        Assert.Empty(cut.FindAll(".grading-item")[0].QuerySelectorAll(".apm-error"));
    }

    [Fact]
    public void OnceTheUserEdits_TheMessagesFollowTheValue_NotTheLastSave()
    {
        var form = GradingSchemeForm.FromScheme(new GradingScheme(GradeScale.Points(0m, 15m, true), 5m, GradeRounding.None, PassRule.AverageOnly, GradeAggregation.CreditWeighted, []));
        form.Scale.PassMark = 20m;
        var cut = RenderEditor(form, form.Validate());
        Assert.Contains("GradingErrorPassMarkOutside", cut.Markup);

        FieldByLabel(cut, "GradingPassMarkLabel").Change("10");
        Assert.DoesNotContain("GradingErrorPassMarkOutside", cut.Markup);

        FieldByLabel(cut, "GradingScaleMaxLabel").Change("0");
        Assert.Contains("GradingErrorScaleRange", cut.Find("#" + FieldByLabel(cut, "GradingScaleMaxLabel").GetAttribute("aria-describedby")).TextContent);
    }

    [Fact]
    public void TheServersRefusalOfTheScores_IsShownAndOpensThePanel()
    {
        var cut = RenderEditor(errors: [], scoresOutOfScale: true);

        Assert.Contains("GradingErrorScoresOutOfScale", cut.Find(".grading-section > .apm-error").TextContent);
        Assert.Null(Panel(cut).GetAttribute("hidden"));
    }

    [Fact]
    public void TheServersRefusalOfTheFinalGrades_IsShownOwnMessage_AndOpensThePanel()
    {
        var cut = RenderEditor(errors: [], finalGradesOutOfScale: true);

        var message = cut.Find(".grading-section > .apm-error").TextContent;
        Assert.Contains("GradingErrorFinalGradesOutOfScale", message);
        Assert.DoesNotContain("GradingErrorScoresOutOfScale", cut.Markup);
        Assert.Null(Panel(cut).GetAttribute("hidden"));
    }

    [Fact]
    public void EveryControl_HasALabel_EveryGroupALegend_AndNothingRepeatsAnId()
    {
        var form = GradingSchemeForm.FromScheme(new GradingScheme(GradeScale.Points(0m, 15m, true), 5m, GradeRounding.HalfUp(1), PassRule.AverageOnly,
            GradeAggregation.CreditWeightedBy(new SemesterWeight(1, 2, 1m)), [new ClassificationBand(13m, "very_good")]));
        var cut = RenderEditor(form);
        Open(cut);

        foreach (var control in cut.FindAll(".grading-panel input, .grading-panel select, .grading-panel button"))
        {
            var named = !string.IsNullOrWhiteSpace(control.GetAttribute("aria-label"))
                || control.TagName == "BUTTON" && !string.IsNullOrWhiteSpace(control.TextContent)
                || control.Id is { Length: > 0 } id && cut.FindAll($"label[for='{id}']").Count > 0
                || control.Closest("label") != null;
            Assert.True(named, control.OuterHtml);
        }
        Assert.All(cut.FindAll("fieldset"), f => Assert.NotNull(f.QuerySelector(":scope > legend")));
        Assert.Equal(4, cut.FindAll("fieldset").Count); // scale, rounding, weights, bands
        var ids = cut.FindAll("[id]").Select(e => e.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }

    [Fact]
    public void TheRemoveButtons_NameTheirRow()
    {
        var form = GradingSchemeForm.FromScheme(new GradingScheme(GradeScale.Percentage, 40m, GradeRounding.None, PassRule.AverageOnly,
            GradeAggregation.CreditWeightedBy(new SemesterWeight(1, 2, 1m)), [new ClassificationBand(70m, "first")]));
        var cut = RenderEditor(form);

        var labels = cut.FindAll(".grading-item .cm-delete").Select(b => b.GetAttribute("aria-label")).ToList();
        Assert.Equal(["GradingWeightRemoveLabel", "GradingBandRemoveLabel"], labels);
        Assert.Equal(["GradingWeightRowLabel", "GradingBandRowLabel"], cut.FindAll(".grading-item").Select(i => i.GetAttribute("aria-label")));
    }

    [Fact]
    public void TheStyles_UseNoAnimation_AndOnlyThemeColours()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "StudyLife.sln"))) dir = dir.Parent;
        var css = File.ReadAllText(Path.Combine(dir!.FullName, "src", "StudyLife.Client", "wwwroot", "css", "setup.css"));
        var block = css[css.IndexOf("Grading scheme editor", StringComparison.Ordinal)..];

        // Nothing moves (so "reduce motion" has nothing to turn off) and no literal colour: dark mode follows the variables.
        Assert.DoesNotContain("transition", block);
        Assert.DoesNotContain("animation", block);
        Assert.DoesNotMatch(@"#[0-9a-fA-F]{3,8}\b", block);
        Assert.DoesNotMatch(@"rgba?\(", block);
    }
}
