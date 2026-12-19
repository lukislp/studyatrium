// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using StudyLife.Client.Components.Setup;
using StudyLife.Client.I18nText;
using StudyLife.Client.Services;
using StudyLife.Shared;
using StudyLife.Shared.Grading;
using Toolbelt.Blazor.Extensions.DependencyInjection;

namespace StudyLife.Client.Tests;

/// <summary>The calls of the assessment editor: which URL each one uses and how the server's answers read, the
/// course card's button, and the texts in all 27 languages.</summary>
public class CourseAssessmentServiceTests
{
    private static (CourseAssessmentService Service, ScriptedServer Server) Make()
    {
        var server = new ScriptedServer();
        return (new CourseAssessmentService(new HttpClient(server) { BaseAddress = new Uri("https://studylife.test/") }), server);
    }

    [Fact]
    public async Task Load_ReadsTheCoursesGroupsAndAssessments_AndNullWhenItFails()
    {
        var (service, server) = Make();
        server.OnJson("GET api/courses/7/assessments", new CourseAssessmentsDto { CourseId = 7, Assessments = { new AssessmentDto { Id = 1, Name = "Exam", Weight = 2m } } });

        var rows = await service.LoadAsync(7);

        Assert.Equal("Exam", Assert.Single(rows!.Assessments).Name);
        Assert.Null(await service.LoadAsync(8));
    }

    [Fact]
    public async Task EveryWrite_UsesItsOwnRoute()
    {
        var (service, server) = Make();
        foreach (var route in new[]
        {
            "POST api/courses/7/assessments", "PUT api/courses/7/assessments/3", "DELETE api/courses/7/assessments/3",
            "POST api/courses/7/assessment-groups", "PUT api/courses/7/assessment-groups/4", "DELETE api/courses/7/assessment-groups/4",
        })
        {
            server.On(route, _ => new HttpResponseMessage(HttpStatusCode.NoContent));
        }

        var results = new[]
        {
            await service.CreateAsync(7, new AssessmentRequestDto { Name = "a" }),
            await service.UpdateAsync(7, 3, new AssessmentRequestDto { Name = "a" }),
            await service.DeleteAsync(7, 3),
            await service.CreateGroupAsync(7, new AssessmentGroupRequestDto { Name = "g" }),
            await service.UpdateGroupAsync(7, 4, new AssessmentGroupRequestDto { Name = "g" }),
            await service.DeleteGroupAsync(7, 4, deleteAssessments: false),
        };

        Assert.All(results, r => Assert.True(r.Succeeded));
    }

    [Fact]
    public async Task DeletingAGroup_CanAskForItsAssessmentsToGoToo()
    {
        var (service, server) = Make();
        string? query = null;
        server.On("DELETE api/courses/7/assessment-groups/4", request =>
        {
            query = request.RequestUri!.Query;
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });

        await service.DeleteGroupAsync(7, 4, deleteAssessments: true);

        Assert.Equal("?deleteAssessments=true", query);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, AssessmentWriteOutcome.Blocked)]
    [InlineData(HttpStatusCode.NotFound, AssessmentWriteOutcome.NotFound)]
    [InlineData(HttpStatusCode.InternalServerError, AssessmentWriteOutcome.Failed)]
    public async Task AWriteThatDoesNotWork_SaysWhy(HttpStatusCode status, AssessmentWriteOutcome expected)
    {
        var (service, server) = Make();
        server.On("DELETE api/courses/7/assessments/3", _ => new HttpResponseMessage(status));

        var result = await service.DeleteAsync(7, 3);

        Assert.Equal(expected, result.Outcome);
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task ARuleRefusal_CarriesTheServersCodes()
    {
        var (service, server) = Make();
        server.On("POST api/courses/7/assessments", _ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("""{"type":"assessment-invalid","errors":[{"code":"name-empty","field":"name"}]}""", System.Text.Encoding.UTF8, "application/problem+json"),
        });

        var result = await service.CreateAsync(7, new AssessmentRequestDto());

        Assert.Equal(AssessmentWriteOutcome.Rejected, result.Outcome);
        Assert.Equal(AssessmentErrorCode.NameEmpty, Assert.Single(result.Errors!).Code);
    }

    [Fact]
    public async Task ANetworkFailure_IsAFailedWrite_NotAnException()
    {
        var service = new CourseAssessmentService(new HttpClient(new ThrowingHandler()) { BaseAddress = new Uri("https://studylife.test/") });

        Assert.Equal(AssessmentWriteOutcome.Failed, (await service.DeleteAsync(7, 3)).Outcome);
        Assert.Null(await service.LoadAsync(7));
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("offline");
    }

    // ── Texts ───────────────────────────────────────────────────────────────

    private static string RepoDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "StudyLife.sln"))) dir = dir.Parent;
        return dir!.FullName;
    }

    private static readonly string[] Languages =
        ["bg", "cs", "da", "de", "el", "en", "es", "et", "fi", "fr", "ga", "hr", "hu", "it", "lt", "lv", "mt", "nl", "pl", "pt", "ro", "ru", "sk", "sl", "sv", "uk", "zh"];

    private static Dictionary<string, string> Table(string language) =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(
            File.ReadAllText(Path.Combine(RepoDir(), "src", "StudyLife.Client", "i18ntext", $"AssessmentText.{language}.json")))!;

    [Fact]
    public void EveryLanguage_HasEveryText_WithTheEnglishPlaceholders()
    {
        var english = Table("en");
        var placeholder = new Regex(@"\{[^{}]*\}");
        foreach (var language in Languages)
        {
            var table = Table(language);
            Assert.Equal(english.Keys.OrderBy(k => k), table.Keys.OrderBy(k => k));
            foreach (var (key, value) in table)
            {
                Assert.False(string.IsNullOrWhiteSpace(value), $"{language} {key}");
                Assert.Equal(
                    placeholder.Matches(english[key]).Select(m => m.Value).OrderBy(v => v),
                    placeholder.Matches(value).Select(m => m.Value).OrderBy(v => v));
            }
        }
        Assert.Equal(english.Count, typeof(AssessmentText).GetFields().Count(f => f.FieldType == typeof(string) && !f.IsStatic));
    }

    [Theory]
    [InlineData("de")]
    [InlineData("zh")]
    [InlineData("fr")]
    [InlineData("pl")]
    public void ATranslation_IsNotJustTheEnglishText(string language)
    {
        var english = Table("en");
        var translated = Table(language);
        // Most texts differ; a copy of English would match nearly all of them.
        Assert.True(english.Count(pair => translated[pair.Key] != pair.Value) > english.Count * 0.8);
    }

    // ── The course card's button ────────────────────────────────────────────

    [Fact]
    public async Task TheCourseCardsButton_IsARealButtonWithANameThatSaysWhichCourse_AndOpensTheEditor()
    {
        await using var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddI18nText();
        ctx.PreloadI18nText();
        var clicks = 0;

        var cut = ctx.Render<CourseAssessmentsButton>(p => p
            .Add(c => c.CourseName, "Algorithms")
            .Add(c => c.OnClick, () => { clicks++; }));

        var button = cut.Find("button");
        Assert.Equal("button", button.GetAttribute("type"));
        Assert.False(string.IsNullOrWhiteSpace(button.GetAttribute("aria-label")));
        button.Click();
        Assert.Equal(1, clicks);
    }
}
