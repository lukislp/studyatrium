// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Text.Json;
using System.Text.RegularExpressions;
using StudyLife.Client.I18nText;
using StudyLife.Client.Models;
using StudyLife.Client.Services;
using StudyLife.Shared;
using StudyLife.Shared.Grading;

namespace StudyLife.Client.Tests;

/// <summary>The words of the grading editor: every rule code has a message, the server's coded answer maps
/// onto the same codes, the preview line reads well, and every language has every text.</summary>
[Collection(LocalDateStateCollection.Name)]
public class GradingTextsTests : IDisposable
{
    private readonly string _language = LocalDate.Language;

    public void Dispose() => LocalDate.Language = _language;

    private static string RepoDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "StudyLife.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    internal static GradingText Texts(string language)
    {
        var path = Path.Combine(RepoDir(), "src", "StudyLife.Client", "i18ntext", $"GradingText.{language}.json");
        var table = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path))!;
        var texts = new GradingText();
        foreach (var field in typeof(GradingText).GetFields().Where(f => f.FieldType == typeof(string) && !f.IsStatic))
            field.SetValue(texts, table[field.Name]);
        return texts;
    }

    private static GradingText KeyTexts()
    {
        var texts = new GradingText();
        foreach (var field in typeof(GradingText).GetFields().Where(f => f.FieldType == typeof(string) && !f.IsStatic))
            field.SetValue(texts, field.Name);
        return texts;
    }

    [Fact]
    public void EveryRuleCode_HasAMessage_AndTheOnesAFormCanBreakHaveTheirOwn()
    {
        var t = KeyTexts();
        var own = new HashSet<string>();
        foreach (var code in Enum.GetValues<GradingSchemeErrorCode>())
        {
            var text = GradingTexts.ErrorText(t, code);
            Assert.False(string.IsNullOrEmpty(text), code.ToString());
            own.Add(text!);
        }
        // Missing/unknown value, "none" with decimals and "pass/fail without 1" share the "not valid" text; every other code is distinct.
        Assert.Equal(Enum.GetValues<GradingSchemeErrorCode>().Length - 5, own.Count);
        Assert.Equal("GradingErrorInvalid", GradingTexts.ErrorText(t, GradingSchemeErrorCode.MissingValue));
        Assert.Equal("GradingErrorBandOrder", GradingTexts.ErrorText(t, GradingSchemeErrorCode.BandsNotStrictlyOrdered));
    }

    [Fact]
    public void AFieldsMessages_AreJoined_AndOtherFieldsAreLeftOut()
    {
        var errors = new[]
        {
            new GradingSchemeError(GradingSchemeErrorCode.PassMarkOutsideScale, "passMark"),
            new GradingSchemeError(GradingSchemeErrorCode.ScaleRangeInvalid, "scale.max"),
        };

        Assert.Equal("GradingErrorPassMarkOutside", GradingTexts.MessageFor(KeyTexts(), errors, "passMark"));
        Assert.Null(GradingTexts.MessageFor(KeyTexts(), errors, "rounding.decimals"));
        Assert.Null(GradingTexts.MessageFor(KeyTexts(), null, "passMark"));
    }

    [Theory]
    [InlineData("pass-mark-outside-scale", GradingSchemeErrorCode.PassMarkOutsideScale)]
    [InlineData("scale-range-invalid", GradingSchemeErrorCode.ScaleRangeInvalid)]
    [InlineData("band-label-key-duplicate", GradingSchemeErrorCode.BandLabelKeyDuplicate)]
    [InlineData("weights-all-zero", GradingSchemeErrorCode.WeightsAllZero)]
    [InlineData("something-new", GradingSchemeErrorCode.MissingValue)]
    [InlineData("", GradingSchemeErrorCode.MissingValue)]
    public void TheServersKebabCodes_AreTheRuleCodes(string kebab, GradingSchemeErrorCode expected) =>
        Assert.Equal(expected, GradingProblem.ParseCode(kebab));

    [Fact]
    public void EveryRuleCode_RoundTripsThroughTheServersKebabCase()
    {
        foreach (var code in Enum.GetValues<GradingSchemeErrorCode>())
        {
            var kebab = Regex.Replace(code.ToString(), "(?<!^)([A-Z])", "-$1").ToLowerInvariant();
            Assert.Equal(code, GradingProblem.ParseCode(kebab));
        }
    }

    [Fact]
    public void ASchemeProblem_IsReadWithItsCodedErrors()
    {
        const string json = """
            {"type":"grading-scheme-invalid","title":"x","status":400,
             "errors":[{"code":"pass-mark-outside-scale","field":"gradingScheme.passMark"},
                       {"code":"scale-range-invalid","field":"courses[1].scaleOverride.scale.max"}]}
            """;

        var problem = GradingProblem.TryParse(json)!;

        Assert.False(problem.IsScoresOutOfScale);
        Assert.Equal(
            [new GradingSchemeError(GradingSchemeErrorCode.PassMarkOutsideScale, "gradingScheme.passMark"),
             new GradingSchemeError(GradingSchemeErrorCode.ScaleRangeInvalid, "courses[1].scaleOverride.scale.max")],
            problem.Errors);
    }

    [Fact]
    public void TheScoresRefusal_TellsWhichKindsOfValuesWouldLeaveTheScale()
    {
        static GradingProblem Parse(params string[] codes)
        {
            var errors = string.Join(",", codes.Select(c => "{\"code\":\"" + c + "\",\"field\":\"courses.100001\"}"));
            return GradingProblem.TryParse("{\"type\":\"assessment-scores-out-of-scale\",\"errors\":[" + errors + "]}")!;
        }

        var scores = Parse("assessment-score-out-of-scale");
        Assert.True(scores.AssessmentScoresOutOfScale);
        Assert.False(scores.FinalGradesOutOfScale);

        var grades = Parse("final-grade-out-of-scale");
        Assert.False(grades.AssessmentScoresOutOfScale);
        Assert.True(grades.FinalGradesOutOfScale);

        var both = Parse("assessment-score-out-of-scale", "final-grade-out-of-scale");
        Assert.True(both.AssessmentScoresOutOfScale);
        Assert.True(both.FinalGradesOutOfScale);

        // A server that names nothing (an older one) is read as the scores refusal it always was.
        var unnamed = GradingProblem.TryParse("""{"type":"assessment-scores-out-of-scale","errors":[]}""")!;
        Assert.True(unnamed.AssessmentScoresOutOfScale);
        Assert.False(unnamed.FinalGradesOutOfScale);

        var draft = StudyProgramDraft.ForNew();
        var issues = draft.IssuesFromServer(grades);
        Assert.True(issues.FinalGradesOutOfScale);
        Assert.False(issues.ScoresOutOfScale);
        Assert.False(issues.Other);
        Assert.True(issues.Any);
    }

    [Fact]
    public void ATypeAsAUri_AndTheScoresRefusal_AreRecognised()
    {
        var problem = GradingProblem.TryParse("""{"type":"https://studylife.test/problems/assessment-scores-out-of-scale","errors":[{"code":"x","field":"courses.100001"}]}""")!;

        Assert.True(problem.IsScoresOutOfScale);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"type":"something-else"}""")]
    [InlineData("""{"title":"no type"}""")]
    public void AnythingThatIsNoGradingProblem_IsNotOne(string? body) => Assert.Null(GradingProblem.TryParse(body));

    [Fact]
    public void ServerErrors_AreSortedOntoTheSchemeAndTheCourseOfTheirIndex()
    {
        var draft = StudyProgramDraft.FromStructure(new StudyProgramStructureDto
        {
            Id = 7,
            Name = "Mine",
            Version = 1,
            Courses =
            [
                new() { Id = 100001, Semester = 1, Name = "A", Ects = 5 },
                new() { Id = 100002, Semester = 1, Name = "B", Ects = 5 },
            ],
        });
        var problem = new GradingProblem(GradingProblem.SchemeInvalidType,
        [
            new(GradingSchemeErrorCode.PassMarkOutsideScale, "gradingScheme.passMark"),
            new(GradingSchemeErrorCode.ScaleRangeInvalid, "courses[1].scaleOverride.scale.max"),
        ]);

        var issues = draft.IssuesFromServer(problem);

        Assert.Equal([new GradingSchemeError(GradingSchemeErrorCode.PassMarkOutsideScale, "passMark")], issues.SchemeErrors);
        Assert.False(issues.CourseGradingErrors.ContainsKey(draft.Courses[0]));
        Assert.Equal([new GradingSchemeError(GradingSchemeErrorCode.ScaleRangeInvalid, "scaleOverride.scale.max")], issues.CourseGradingErrors[draft.Courses[1]]);
        Assert.False(issues.Other);
        Assert.True(issues.Any);
    }

    [Fact]
    public void ARefusalWithNothingToPlace_FallsBackToTheGenericMessage_AndTheScoresRefusalHasItsOwn()
    {
        var draft = StudyProgramDraft.ForNew();

        Assert.True(draft.IssuesFromServer(new GradingProblem(GradingProblem.SchemeInvalidType, [])).Other);
        var scores = draft.IssuesFromServer(new GradingProblem(GradingProblem.ScoresOutOfScaleType, [new(GradingSchemeErrorCode.MissingValue, "courses.100001")]));
        Assert.True(scores.ScoresOutOfScale);
        Assert.False(scores.Other);
    }

    [Fact]
    public void ThePreviewLine_OfTheGermanyPreset_ReadsLikeTheDesignedExample()
    {
        LocalDate.Language = "en";

        Assert.Equal("German grade (1 to 5) · Pass from 4.0 · no rounding · weighted by ECTS",
            GradingSummary.Describe(GradingPresets.Germany, Texts("en")));
        LocalDate.Language = "de";
        try
        {
            Assert.Equal("Deutsche Note (1 bis 5) · Bestanden ab 4,0 · keine Rundung · Gewichtung nach ECTS",
                GradingSummary.Describe(GradingPresets.Germany, Texts("de")));
        }
        finally
        {
            LocalDate.Language = "en";
        }
    }

    [Fact]
    public void ThePreviewLine_NamesWhatIsDifferent()
    {
        LocalDate.Language = "en";
        var scheme = new GradingScheme(GradeScale.Points(0m, 15m, true), 5m, GradeRounding.HalfUp(1), PassRule.EveryAssessment,
            GradeAggregation.CreditWeightedBy(new SemesterWeight(1, 2, 1m)), [new ClassificationBand(13m, "very_good")]);

        Assert.Equal(
            "Points 0 to 15 · Pass from 5 · rounded half up (decimal places: 1) · every assessment must pass · weighted by ECTS and semester · classification bands: 1",
            GradingSummary.Describe(scheme, Texts("en")));
        Assert.DoesNotContain("Pass from", GradingSummary.Describe(new GradingScheme(GradeScale.PassFail, 1m, GradeRounding.None, PassRule.AverageOnly,
            GradeAggregation.CreditWeighted, []), Texts("en")));
    }

    [Fact]
    public void TheCoursePreview_IsLikeTheProgramme_OrNamesTheOwnSettings()
    {
        LocalDate.Language = "en";
        var t = Texts("en");
        Assert.Equal("Like the programme", GradingSummary.DescribeCourse(CourseGradingForm.From(null, null), t));

        var form = CourseGradingForm.From(new CourseScaleOverride(GradeScale.Percentage, 40m), PassRule.EveryAssessment);
        Assert.Equal("Percentage (0 to 100) · Pass from 40 · every assessment passes", GradingSummary.DescribeCourse(form, t));
    }

    [Fact]
    public void ThePresetPicker_NamesAKnownPreset_AndShowsTheIdOfAnewOne()
    {
        var t = Texts("en");
        Assert.Equal("Germany", GradingTexts.PresetName(t, GradingPresets.GermanyId));
        Assert.Equal("Switzerland", GradingTexts.PresetName(t, GradingPresets.SwitzerlandId));
        Assert.Equal("United Kingdom", GradingTexts.PresetName(t, GradingPresets.UnitedKingdomId));
        Assert.Equal("XX", GradingTexts.PresetName(t, "xx"));
        Assert.Equal("Upper second (2:1)", GradingTexts.BandKeyName(t, "upper_second"));
        Assert.Equal("custom_key", GradingTexts.BandKeyName(t, "custom_key"));
    }

    private static readonly string[] Languages =
        ["bg", "cs", "da", "de", "el", "en", "es", "et", "fi", "fr", "ga", "hr", "hu", "it", "lt", "lv", "mt", "nl", "pl", "pt", "ro", "ru", "sk", "sl", "sv", "uk", "zh"];

    [Fact]
    public void EveryLanguage_HasEveryText_WithTheEnglishPlaceholders()
    {
        var english = JsonSerializer.Deserialize<Dictionary<string, string>>(
            File.ReadAllText(Path.Combine(RepoDir(), "src", "StudyLife.Client", "i18ntext", "GradingText.en.json")))!;
        var placeholder = new Regex(@"\{[^{}]*\}");
        foreach (var language in Languages)
        {
            var table = JsonSerializer.Deserialize<Dictionary<string, string>>(
                File.ReadAllText(Path.Combine(RepoDir(), "src", "StudyLife.Client", "i18ntext", $"GradingText.{language}.json")))!;
            Assert.Equal(english.Keys.OrderBy(k => k), table.Keys.OrderBy(k => k));
            foreach (var (key, value) in table)
            {
                Assert.False(string.IsNullOrWhiteSpace(value), $"{language} {key}");
                Assert.Equal(
                    placeholder.Matches(english[key]).Select(m => m.Value).OrderBy(v => v),
                    placeholder.Matches(value).Select(m => m.Value).OrderBy(v => v));
            }
        }
        // The text table has a field for every key (the generator makes a wrong key a compile error; this guards the class itself).
        Assert.Equal(english.Count, typeof(GradingText).GetFields().Count(f => f.FieldType == typeof(string) && !f.IsStatic));
    }

    [Theory]
    [InlineData("de")]
    [InlineData("zh")]
    [InlineData("fr")]
    public void ATranslation_IsNotJustTheEnglishText(string language)
    {
        var english = Texts("en");
        var translated = Texts(language);

        Assert.NotEqual(english.GradingTitle, translated.GradingTitle);
        Assert.NotEqual(english.GradingErrorBandOrder, translated.GradingErrorBandOrder);
        Assert.NotEqual(english.GradingWeightsDesc, translated.GradingWeightsDesc);
    }
}
