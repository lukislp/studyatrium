// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using StudyLife.Client.Models;
using StudyLife.Client.Pages;
using StudyLife.Client.Services;
using StudyLife.Client.Shared;
using StudyLife.Shared;
using Xunit.Abstractions;

namespace StudyLife.Client.Tests;

/// <summary>
/// Accessibility PR 7 (audit W-S7, WCAG 1.3.1 / 2.4.6): every routed page renders exactly one h1, the
/// cards and sections below it are h2 (h3 for the part of a card), and no level is skipped, so the
/// VoiceOver rotor and the headings list of a screen reader are usable. The pages are rendered the way
/// the app renders them and their markup is parsed; texts render as their keys here (see
/// AiConsentFixtures.Register), which is enough: the test is about the elements, not the words.
/// </summary>
public class HeadingOutlinePageTests(ITestOutputHelper output) : ConsentBunitTest
{
    /// <summary>The app's services, with the scripted server behind the HTTP client and the browser-only
    /// parts replaced by the same no-op / fake implementations the other page tests use.</summary>
    private ScriptedServer Arrange(Action<ScriptedServer>? script = null)
    {
        var server = new ScriptedServer()
            .OnJson("GET api/settings", new UserSettings())
            .OnJson("GET api/courses", new[] { new CourseDto { Id = 1, Name = "Math", Code = "M1", Icon = "M", Color = "#112233" } })
            .OnJson("GET api/sessions", Array.Empty<StudySession>())
            .OnJson("GET api/notes", Array.Empty<NoteDto>())
            .OnJson("GET api/auth/methods", new AuthMethodsDto { PasswordSignIn = true });
        script?.Invoke(server);
        var state = AiConsentFixtures.Register(Ctx, server);
        var js = new StubJSRuntime();
        Services.AddSingleton(new SessionTokenStore(js));
        Services.AddSingleton<IClientPlatform>(new FakePlatform());
        Services.AddSingleton<IServerLinks>(new HttpServerLinks(new HttpClient { BaseAddress = new Uri("https://studylife.test/") }));
        Services.AddSingleton<INativeAppAuth>(new NoNativeAppAuth());
        Services.AddSingleton<INativePush>(new NoNativePush());
        Services.AddSingleton<INativeIcsIntake>(new NoNativeIcsIntake());
        Services.AddSingleton<INativeHealthData>(new NoNativeHealthData());
        Services.AddSingleton<INativeTelemetry>(new NoNativeTelemetry());
        Services.AddSingleton<IFileDownloadService>(new RecordingFileDownloads());
        Services.AddSingleton<NotificationService>();
        Services.AddSingleton<TimerService>();
        Ctx.JSInterop.Setup<bool>("isNarrowViewport").SetResult(false);
        _ = state;
        return server;
    }

    /// <summary>Waits until the page has drawn at least <paramref name="minH2"/> section headings (its cards
    /// load asynchronously), then asserts the outline.</summary>
    private void AssertOutline<T>(IRenderedComponent<T> cut, int minH2) where T : IComponent
    {
        cut.WaitForAssertion(
            () => Assert.True(cut.FindAll("h2").Count >= minH2, $"waiting for {minH2} h2, outline: {HeadingOutline.Describe(HeadingOutline.Levels(cut))}"),
            ChainTimeout);
        var levels = HeadingOutline.Levels(cut);
        output.WriteLine($"{typeof(T).Name}: {HeadingOutline.Describe(levels)} (h1={levels.Count(l => l == 1)}, h2={levels.Count(l => l == 2)}, h3={levels.Count(l => l == 3)})");
        Assert.Null(HeadingOutline.Problem(levels));
    }

    [Fact]
    public void Dashboard_has_one_h1_and_its_cards_are_h2()
    {
        Arrange();
        AssertOutline(Render<StudyLife.Client.Pages.Index>(), minH2: 4);
    }

    [Fact]
    public void Calendar_has_a_hidden_h1_and_the_week_title_is_an_h2()
    {
        Arrange();
        var cut = Render<Calendar>();
        AssertOutline(cut, minH2: 1);
        Assert.Contains("visually-hidden", cut.Find("h1").ClassList);
    }

    [Fact]
    public async Task Focus_has_a_hidden_h1_named_like_the_navigation_entry()
    {
        Arrange();
        var cut = Render<Focus>();
        AssertOutline(cut, minH2: 0);
        Assert.Contains("visually-hidden", cut.Find("h1").ClassList);
        // Same word as the sidebar link ("Focus"), not the longer browser-tab title.
        var nav = await Ctx.Services.GetRequiredService<Toolbelt.Blazor.I18nText.I18nText>()
            .GetTextTableAsync<StudyLife.Client.I18nText.MainLayoutText>(new TextOwner());
        Assert.False(string.IsNullOrEmpty(nav.Focus));
        Assert.Equal(nav.Focus, cut.Find("h1").TextContent);
    }

    private sealed class TextOwner : ComponentBase;

    [Fact]
    public void Planner_has_a_hidden_h1()
    {
        Arrange();
        var cut = Render<Planner>();
        AssertOutline(cut, minH2: 0);
        Assert.Contains("visually-hidden", cut.Find("h1").ClassList);
    }

    [Fact]
    public void Notes_has_one_h1_and_the_list_is_an_h2()
    {
        Arrange();
        AssertOutline(Render<Notes>(), minH2: 1);
    }

    [Fact]
    public void Stats_has_one_h1_and_its_cards_are_h2()
    {
        Arrange();
        AssertOutline(Render<Stats>(), minH2: 3);
    }

    [Fact]
    public void Setup_has_one_h1_and_its_cards_are_h2()
    {
        Arrange();
        AssertOutline(Render<Setup>(), minH2: 5);
    }

    [Fact]
    public void Report_has_one_h1_and_the_document_title_is_not_a_heading()
    {
        Arrange();
        var cut = Render<Report>();
        AssertOutline(cut, minH2: 3);
        // The title of the printable document repeats the page title: drawn, but no second h1.
        Assert.Equal("true", cut.Find(".report-doc-head .report-title").GetAttribute("aria-hidden"));
    }

    [Fact]
    public void WeekPlan_has_one_h1_and_the_document_title_is_not_a_heading()
    {
        Arrange();
        var cut = Render<WeekPlan>();
        AssertOutline(cut, minH2: 2);
        Assert.Equal("true", cut.Find(".report-doc-head .report-title").GetAttribute("aria-hidden"));
    }

    [Fact]
    public void Wrapped_has_one_h1()
    {
        Arrange();
        AssertOutline(Render<Wrapped>(), minH2: 0);
    }

    [Fact]
    public void Login_has_one_h1()
    {
        Arrange();
        AssertOutline(Render<Login>(), minH2: 0);
    }

    [Fact]
    public void Register_has_one_h1()
    {
        Arrange();
        AssertOutline(Render<Register>(), minH2: 0);
    }

    [Fact]
    public void Link_has_one_h1()
    {
        Arrange();
        AssertOutline(Render<Link>(), minH2: 0);
    }

    [Fact]
    public void The_not_found_page_has_a_hidden_h1()
    {
        Arrange();
        var cut = Render<NotFoundMessage>();
        AssertOutline(cut, minH2: 0);
        Assert.Contains("visually-hidden", cut.Find("h1").ClassList);
    }
}
