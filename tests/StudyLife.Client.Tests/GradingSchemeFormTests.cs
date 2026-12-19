// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Client.Models;
using StudyLife.Shared;
using StudyLife.Shared.Grading;

namespace StudyLife.Client.Tests;

/// <summary>The form model behind the grading scheme editor: scheme to form and back for every scale
/// kind, what the preset picker does, and that the rules are GradingSchemeRules' answer.</summary>
public class GradingSchemeFormTests
{
    private static GradingScheme Scheme(
        GradeScale scale, decimal passMark, GradeRounding? rounding = null, PassRule rule = PassRule.AverageOnly,
        SemesterWeight[]? weights = null, ClassificationBand[]? bands = null) =>
        new(scale, passMark, rounding ?? GradeRounding.None, rule,
            GradeAggregation.CreditWeightedBy(weights ?? []), bands ?? []);

    public static TheoryData<string, GradingScheme> Schemes => new()
    {
        { "germany", GradingPresets.Germany },
        { "german with rounding", Scheme(GradeScale.German, 4.0m, GradeRounding.HalfUp(1), PassRule.EveryAssessment) },
        { "percentage", Scheme(GradeScale.Percentage, 40m, GradeRounding.Truncate(0)) },
        { "percentage with bands and weights", Scheme(GradeScale.Percentage, 40m, weights:
            [new(1, 1, 0m), new(2, 3, 1m), new(4, 6, 2m)], bands:
            [new(70m, "first"), ClassificationBand.User(60m, "Upper 2:1"), new(50m, "lower_second")]) },
        { "points higher is better", Scheme(GradeScale.Points(0m, 15m, true), 5m, bands: [new(13m, "very_good")]) },
        { "points lower is better", Scheme(GradeScale.Points(1m, 6m, false), 4m, GradeRounding.HalfUp(2)) },
        { "pass fail", Scheme(GradeScale.PassFail, 1m, rule: PassRule.EveryAssessment) },
    };

    [Theory]
    [MemberData(nameof(Schemes))]
    public void ASchemeSurvivesTheRoundTripThroughTheForm(string name, GradingScheme scheme)
    {
        Assert.True(GradingSchemeRules.IsValid(scheme), name);

        var back = GradingSchemeForm.FromScheme(scheme).ToScheme();

        Assert.True(GradingSchemeForm.Equivalent(scheme, back), name);
        Assert.True(GradingSchemeRules.IsValid(back), name);
    }

    [Fact]
    public void ANewForm_IsTheGermanyPreset()
    {
        var form = GradingSchemeForm.Germany();

        Assert.Equal(GradingPresets.GermanyId, form.MatchingPresetId);
        Assert.False(form.IsChanged);
        Assert.Null(form.ToSchemeIfChanged());
        Assert.Empty(form.Validate());
    }

    [Fact]
    public void EveryPresetCanBeAppliedAndIsRecognisedAgain()
    {
        foreach (var preset in GradingPresets.All)
        {
            var form = GradingSchemeForm.FromScheme(Scheme(GradeScale.Percentage, 30m));
            Assert.True(form.ApplyPreset(preset.Id));
            Assert.Equal(preset.Id, form.MatchingPresetId);
            Assert.True(GradingSchemeForm.Equivalent(preset.Scheme, form.ToScheme()));
        }
        Assert.False(GradingSchemeForm.Germany().ApplyPreset("nowhere"));
    }

    [Fact]
    public void ACustomisedScheme_MatchesNoPreset_AndIsSent()
    {
        var form = GradingSchemeForm.Germany();
        form.ChooseRounding(RoundingMode.HalfUp);

        Assert.Null(form.MatchingPresetId);
        Assert.True(form.IsChanged);
        Assert.Equal(RoundingMode.HalfUp, form.ToSchemeIfChanged()!.Rounding.Mode);
        Assert.Equal(1, form.ToSchemeIfChanged()!.Rounding.Decimals);
    }

    [Fact]
    public void ChangingBackToWhatWasLoaded_IsNotAChange()
    {
        var form = GradingSchemeForm.FromScheme(Scheme(GradeScale.Percentage, 40m));
        form.Scale.PassMark = 55m;
        Assert.True(form.IsChanged);

        form.Scale.PassMark = 40m;

        Assert.False(form.IsChanged);
    }

    [Theory]
    [InlineData(GradeScaleKind.GermanGrade, 1.0, 5.0, false, 4.0)]
    [InlineData(GradeScaleKind.Percentage, 0.0, 100.0, true, 50.0)]
    [InlineData(GradeScaleKind.Points, 0.0, 15.0, true, 5.0)]
    [InlineData(GradeScaleKind.PassFail, 0.0, 1.0, true, 1.0)]
    public void ChoosingAScaleKind_StartsWithValuesThatAreValid(GradeScaleKind kind, double min, double max, bool higher, double passMark)
    {
        var form = GradingSchemeForm.FromScheme(Scheme(kind == GradeScaleKind.GermanGrade ? GradeScale.Percentage : GradeScale.German, kind == GradeScaleKind.GermanGrade ? 50m : 4m));

        form.ChooseScaleKind(kind);

        Assert.Equal(kind, form.Scale.Kind);
        Assert.Equal((decimal)min, form.Scale.Min);
        Assert.Equal((decimal)max, form.Scale.Max);
        Assert.Equal(higher, form.Scale.HigherIsBetter);
        Assert.Equal((decimal)passMark, form.Scale.EffectivePassMark);
        Assert.Empty(form.Validate());
    }

    [Fact]
    public void ChoosingAnotherScaleKind_DropsTheBands_TheyBelongToTheOldScale()
    {
        var form = GradingSchemeForm.FromScheme(Scheme(GradeScale.Percentage, 40m, bands: [new(70m, "first")]));

        form.ChooseScaleKind(GradeScaleKind.Percentage);
        Assert.Single(form.Bands);

        form.ChooseScaleKind(GradeScaleKind.Points);
        Assert.Empty(form.Bands);
    }

    [Fact]
    public void FieldsAreOnlyOfferedForTheKindThatHasThem()
    {
        var points = ScaleForm.ForKind(GradeScaleKind.Points);
        Assert.True(points.ShowRange);
        Assert.True(points.ShowPassMark);

        var german = ScaleForm.ForKind(GradeScaleKind.GermanGrade);
        Assert.False(german.ShowRange);
        Assert.True(german.ShowPassMark);

        var passFail = ScaleForm.ForKind(GradeScaleKind.PassFail);
        Assert.False(passFail.ShowRange);
        Assert.False(passFail.ShowPassMark);
        passFail.PassMark = 7m; // a leftover typed before switching never reaches the scheme
        Assert.Equal(1m, passFail.EffectivePassMark);
    }

    [Fact]
    public void RoundingNone_HasNoDecimals_ARoundingModeStartsWithOne()
    {
        var form = GradingSchemeForm.FromScheme(Scheme(GradeScale.German, 4m, GradeRounding.HalfUp(2)));

        form.ChooseRounding(RoundingMode.None);
        Assert.Equal(0, form.Decimals);
        Assert.Equal(GradeRounding.None, form.ToScheme().Rounding);

        form.ChooseRounding(RoundingMode.Truncate);
        Assert.Equal(new GradeRounding(RoundingMode.Truncate, 1), form.ToScheme().Rounding);
    }

    [Fact]
    public void AddingRows_StartsWithSensibleValues()
    {
        var form = GradingSchemeForm.FromScheme(Scheme(GradeScale.Percentage, 40m));

        var first = form.AddWeight();
        var second = form.AddWeight();
        Assert.Equal((1, 1), (first.FirstSemester, first.LastSemester));
        Assert.Equal((2, 2), (second.FirstSemester, second.LastSemester));
        Assert.Empty(form.Validate());

        form.AddBand(); // starts at the best value of the scale
        Assert.Equal(100m, form.Bands[0].Threshold);
        form.Bands[0].Label = "first";
        form.AddBand();
        form.Bands[1].Threshold = 70m;
        form.Bands[1].Label = "2:1";
        Assert.Empty(form.Validate());
    }

    [Fact]
    public void AUserBandName_IsFreeText_TrimmedAndKeptAsTyped()
    {
        var form = GradingSchemeForm.FromScheme(Scheme(GradeScale.Percentage, 40m));
        form.AddBand().Label = "  Mit Auszeichnung – 2:1 äöü ";

        var band = form.ToScheme().Bands[0];

        Assert.Equal("Mit Auszeichnung – 2:1 äöü", band.Label);
        Assert.Equal("", band.LabelKey);
        Assert.True(band.IsUserBand);
        Assert.Empty(form.Validate());
    }

    [Fact]
    public void APresetBand_KeepsItsKey_AndSurvivesTheRoundTrip()
    {
        var scheme = Scheme(GradeScale.Percentage, 40m, bands: [new(70m, "uk.first"), ClassificationBand.User(60m, "2:1")]);
        var form = GradingSchemeForm.FromScheme(scheme);

        Assert.True(form.Bands[0].IsPreset);
        Assert.False(form.Bands[1].IsPreset);
        Assert.True(GradingSchemeForm.Equivalent(scheme, form.ToScheme()));
    }

    [Fact]
    public void BrokenValues_AreReportedWithTheRulesOwnCodesAndFields()
    {
        var form = GradingSchemeForm.FromScheme(Scheme(GradeScale.Points(0m, 15m, true), 5m));
        form.Scale.Max = 0m;
        Assert.Contains(form.Validate(), e => e is { Code: GradingSchemeErrorCode.ScaleRangeInvalid, Field: "scale.max" });

        form.Scale.Max = 15m;
        form.Scale.PassMark = 20m;
        Assert.Contains(form.Validate(), e => e is { Code: GradingSchemeErrorCode.PassMarkOutsideScale, Field: "passMark" });

        form.Scale.PassMark = 5m;
        form.AddWeight().Weight = -1m;
        Assert.Contains(form.Validate(), e => e.Code == GradingSchemeErrorCode.WeightNegative);

        form.Weights.Clear();
        form.AddBand().Label = "";
        Assert.Contains(form.Validate(), e => e is { Code: GradingSchemeErrorCode.BandLabelInvalid, Field: "bands[0].label" });
    }

    [Fact]
    public void ARowTheRulesRefuse_IsSeenOnTheRowsIndex()
    {
        var form = GradingSchemeForm.Germany();
        form.AddWeight();
        var second = form.AddWeight();
        second.FirstSemester = 1; // overlaps the first range

        var errors = form.Validate();

        Assert.Contains(errors, e => e is { Code: GradingSchemeErrorCode.WeightRangesOverlap, Field: "aggregation.periodWeights[1]" });
    }
}
