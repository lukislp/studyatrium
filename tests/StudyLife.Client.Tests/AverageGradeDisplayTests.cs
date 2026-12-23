// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using StudyLife.Client.Components.Dashboard;
using StudyLife.Client.Components.Stats;
using StudyLife.Client.Models;
using StudyLife.Client.Pages;
using StudyLife.Client.Services;
using StudyLife.Client.Shared;
using StudyLife.Shared;
using StudyLife.Shared.Grading;
using Toolbelt.Blazor.Extensions.DependencyInjection;

namespace StudyLife.Client.Tests;

/// <summary>
/// The programme average on the dashboard, the shared progress page and the programme comparison:
/// the programme's own scale first (each programme its own), the German grade as a secondary line only
/// for another scale. A German programme must look as it always did. The decision is
/// <see cref="AverageGradeDisplay"/>, the surfaces only lay it out.
/// </summary>
[Collection(LocalDateStateCollection.Name)]
public class AverageGradeDisplayTests : ConsentBunitTest, IDisposable
{
    private readonly string _language = LocalDate.Language;

    public void Dispose() => LocalDate.Language = _language;

    private const string GermanFormat = "German grade: {0}";

    [Theory]
    [InlineData("en", "3,00", 60.0, "60", "German grade: 3.00")]
    [InlineData("de", "3,00", 60.0, "60", "German grade: 3,00")]
    [InlineData("en", "2,00", 67.5, "67.5", "German grade: 2.00")]
    public void A_percentage_average_leads_and_the_german_grade_follows(string language, string german, double native, string primary, string line)
    {
        LocalDate.Language = language;

        var display = AverageGradeDisplay.Create(german, (decimal)native, GradeScale.Percentage, GermanFormat);

        Assert.Equal(primary, display.Primary);
        Assert.Equal(line, display.GermanLine);
    }

    [Theory]
    [InlineData("en", "1,70", "1.70")]
    [InlineData("de", "1,70", "1,70")]
    public void A_german_programme_shows_the_german_grade_alone(string language, string german, string expected)
    {
        LocalDate.Language = language;

        var display = AverageGradeDisplay.Create(german, 1.7m, GradeScale.German, GermanFormat);

        Assert.Equal(expected, display.Primary);
        Assert.Null(display.GermanLine);
    }

    [Fact]
    public void Without_a_counting_course_there_is_a_dash_and_no_secondary_line()
    {
        LocalDate.Language = "en";

        Assert.Equal(new AverageGradeDisplay("–", null), AverageGradeDisplay.Create("–", null, GradeScale.Percentage, GermanFormat));
        Assert.Equal(new AverageGradeDisplay("–", null), AverageGradeDisplay.Create(null, null, GradeScale.German, GermanFormat));
        // A native value without a German equivalent (pass/fail): no line to write.
        Assert.Null(AverageGradeDisplay.Create("–", 1m, GradeScale.PassFail, GermanFormat).GermanLine);
    }

    [Fact]
    public void The_dashboard_tile_shows_the_native_average_then_the_german_grade_then_the_preview_note()
    {
        LocalDate.Language = "en";

        var cut = Ctx.Render<DashboardProgressCard>(p => p
            .Add(c => c.AvgGradeWeightedLabel, "Avg. grade (weighted)")
            .Add(c => c.AverageGradeLabel, "3,00")
            .Add(c => c.AverageGradeNative, 60m)
            .Add(c => c.GradeScale, GradeScale.Percentage)
            .Add(c => c.GermanGradeFormat, GermanFormat)
            .Add(c => c.AverageGradeIsProvisional, true)
            .Add(c => c.ProvisionalNote, "Preview only"));

        var legends = cut.FindAll(".quota-legend").Select(e => e.TextContent.Trim()).ToList();
        Assert.Contains(legends, l => l.Contains("Avg. grade (weighted)") && l.EndsWith("60"));
        Assert.Contains("German grade: 3.00", legends);
        Assert.Contains("Preview only", legends);
        Assert.True(legends.IndexOf("German grade: 3.00") < legends.IndexOf("Preview only"));
    }

    [Fact]
    public void The_dashboard_tile_of_a_german_programme_is_unchanged()
    {
        LocalDate.Language = "en";

        var cut = Ctx.Render<DashboardProgressCard>(p => p
            .Add(c => c.AvgGradeWeightedLabel, "Avg. grade (weighted)")
            .Add(c => c.AverageGradeLabel, "1,70")
            .Add(c => c.AverageGradeNative, 1.7m)
            .Add(c => c.GermanGradeFormat, GermanFormat));

        var legends = cut.FindAll(".quota-legend").Select(e => e.TextContent.Trim()).ToList();
        Assert.Contains(legends, l => l.Contains("Avg. grade (weighted)") && l.EndsWith("1.70"));
        Assert.DoesNotContain(legends, l => l.Contains("German grade"));
    }

    [Fact]
    public void Each_programme_of_the_comparison_is_written_on_its_own_scale()
    {
        LocalDate.Language = "en";
        var cut = Ctx.Render<StatsProgramComparisonCard>(p => p
            .Add(c => c.Label, "Programmes")
            .Add(c => c.GradeFormat, "Grade {0}")
            .Add(c => c.GermanGradeFormat, GermanFormat)
            .Add(c => c.ProvisionalNote, "Preview only")
            .Add(c => c.SessionCountFormat, "{0}")
            .Add(c => c.EctsFormat, "{0}/{1} ECTS")
            .Add(c => c.Rows, new List<StatsProgramComparisonCard.ProgramRow>
            {
                new("Berlin", true, false, 10, 3, 30, 180, "1,70", 100, false, 1.7m, GradeScale.German),
                new("Leeds", false, false, 5, 2, 20, 120, "3,00", 50, true, 60m, GradeScale.Percentage),
                new("Old", false, true, 1, 1, 10, 60, "2,00", 10),
            }));

        var metas = cut.FindAll(".csr-meta").Select(e => e.TextContent).ToList();
        Assert.Contains("Grade 1.70", metas[0]);
        Assert.DoesNotContain("German grade", metas[0]);
        Assert.Contains("Grade 60 · German grade: 3.00 · Preview only", metas[1]);
        // A row built without a scale (an older caller) is a German one.
        Assert.Contains("Grade 2.00", metas[2]);
        Assert.DoesNotContain("German grade", metas[2]);
    }

    private void RegisterSharedProgress(ProgressShareDto data)
    {
        var server = new ScriptedServer()
            .OnJson("GET api/instance", new InstanceInfoDto { Id = "x", Legal = new LegalLinksDto() })
            .OnJson("GET api/auth/demo", new DemoInfoDto { Demo = false })
            .OnJson("GET api/auth/methods", new AuthMethodsDto { PasswordSignIn = false })
            .OnJson("GET api/progress/shared/tok", data);
        Services.AddSingleton(new HttpClient(server) { BaseAddress = new Uri("https://studylife.test/") });
        Services.AddSingleton(new SessionTokenStore(new StubJSRuntime()));
        Services.AddSingleton<INativeAppAuth>(new NoNativeAuth());
        Services.AddI18nText();
        Ctx.JSInterop.Mode = JSRuntimeMode.Loose;
    }

    private sealed class NoNativeAuth : INativeAppAuth
    {
        public bool IsAvailable => false;
        public Task<string?> AuthenticateAsync(string startPage) => Task.FromResult<string?>(null);
    }

    private IRenderedComponent<LayoutView> RenderSharedProgress() =>
        Render<LayoutView>(p => p
            .Add(c => c.Layout, typeof(PublicLayout))
            .AddChildContent<SharedProgress>(c => c.Add(x => x.Token, "tok")));

    [Fact]
    public void The_shared_progress_page_shows_the_native_average_and_the_german_grade_below()
    {
        LocalDate.Language = "en";
        RegisterSharedProgress(new ProgressShareDto
        {
            TotalEcts = 180,
            EarnedEcts = 60,
            AverageGrade = 3.0m,
            AverageGradeNative = 60m,
            GradeScale = GradeScale.Percentage,
        });

        var cut = RenderSharedProgress();

        cut.WaitForAssertion(() =>
        {
            var stat = cut.FindAll(".progress-share-stat")[1];
            Assert.Equal("60", stat.QuerySelector(".progress-share-stat-value")!.TextContent.Trim());
            Assert.Contains("AvgGradeGermanFormat", stat.TextContent); // the text key stands in for the table here
        }, ChainTimeout);
    }

    [Fact]
    public void The_shared_progress_page_of_a_german_programme_shows_only_the_german_grade()
    {
        LocalDate.Language = "en";
        RegisterSharedProgress(new ProgressShareDto { TotalEcts = 180, EarnedEcts = 60, AverageGrade = 1.7m, AverageGradeNative = 1.7m });

        var cut = RenderSharedProgress();

        cut.WaitForAssertion(() =>
        {
            var stat = cut.FindAll(".progress-share-stat")[1];
            Assert.Equal("1.70", stat.QuerySelector(".progress-share-stat-value")!.TextContent.Trim());
            Assert.DoesNotContain("AvgGradeGermanFormat", stat.TextContent);
        }, ChainTimeout);
    }
}
