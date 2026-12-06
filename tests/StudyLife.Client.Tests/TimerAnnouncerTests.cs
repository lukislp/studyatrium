// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using StudyLife.Client.Models;
using StudyLife.Client.Services;
using StudyLife.Client.Shared;

namespace StudyLife.Client.Tests;

/// <summary>
/// The focus timer is announced on every page (accessibility audit, last open item): the policy that decides
/// what is said is covered by <see cref="TimerAnnouncementPolicyTests"/>; here the session-long service that
/// feeds it with this device's ticks and the layout that hosts the single live region.
/// </summary>
public class TimerAnnouncerTests
{
    // Focus phase of 0 minutes: the first real tick (one second after Start) moves to the break.
    private static readonly TimerMode ShortMode = new() { Id = 1, Name = "Short", Emoji = "T", FocusMinutes = 0, BreakMinutes = 5, Rounds = 2 };
    private static readonly TimerMode LongMode = new() { Id = 2, Name = "Long", Emoji = "T", FocusMinutes = 25, BreakMinutes = 5, Rounds = 4 };

    private static (TimerService Timer, TimerAnnouncer Announcer, List<Announcement> Said) Arrange()
    {
        var timer = new TimerService(new HttpClient { BaseAddress = new Uri("https://studylife.test/") }, new StubJSRuntime());
        var live = new LiveAnnouncer();
        var said = new List<Announcement>();
        live.Announced += said.Add;
        return (timer, new TimerAnnouncer(timer, live), said);
    }

    private static string Describe(TimerAnnouncement a) => $"{a.Kind}:{a.Round}/{a.TotalRounds}";

    [Fact]
    public void AttachingWhileTheTimerIsRunning_AnnouncesNothing()
    {
        var (timer, announcer, said) = Arrange();
        timer.LoadMode(LongMode);
        timer.Start();

        announcer.Attach(Describe);
        timer.Pause();
        timer.Start();

        Assert.Empty(said);
        timer.Reset();
    }

    [Fact]
    public void StartingPausingAndResettingTheTimer_AnnouncesNothing()
    {
        var (timer, announcer, said) = Arrange();
        announcer.Attach(Describe);

        timer.LoadMode(LongMode);
        timer.Start();
        timer.Pause();
        timer.Start();
        timer.Reset();

        Assert.Empty(said);
    }

    [Fact]
    public async Task APhaseChangeOnAnyPage_IsAnnouncedPolitely_ThroughTheSharedAnnouncer()
    {
        var (timer, announcer, said) = Arrange();
        announcer.Attach(Describe);
        timer.LoadMode(ShortMode);

        timer.Start();
        await WaitForAsync(() => said.Count > 0);
        timer.Reset();

        var first = said[0];
        Assert.Equal("BreakStarted:1/2", first.Text);
        Assert.False(first.Assertive);
    }

    [Fact]
    public async Task AfterDetach_NothingIsAnnouncedAnymore()
    {
        var (timer, announcer, said) = Arrange();
        announcer.Attach(Describe);
        announcer.Detach();
        timer.LoadMode(ShortMode);

        timer.Start();
        await Task.Delay(1600);
        timer.Reset();

        Assert.Empty(said);
    }

    [Fact]
    public async Task AttachingAgain_DoesNotSpeakTwice()
    {
        var (timer, announcer, said) = Arrange();
        announcer.Attach(Describe);
        announcer.Attach(Describe);
        timer.LoadMode(ShortMode);

        timer.Start();
        await WaitForAsync(() => said.Count > 0);
        await Task.Delay(300);
        timer.Reset();

        Assert.Single(said);
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (var i = 0; i < 60 && !condition(); i++) await Task.Delay(100);
        Assert.True(condition(), "timed out waiting for the announcement");
    }

    [Fact]
    public void EachKindHasItsOwnLocalisedSentence()
    {
        var t = new I18nText.FocusText
        {
            TimerAnnounceFocus = "Focus, round {0} of {1}",
            PhaseBreak = "Break",
            TimerAnnounceFiveMinutes = "5 minutes left",
            TimerAnnounceOneMinute = "1 minute left",
        };

        Assert.Equal("Focus, round 2 of 4", TimerAnnouncementText.Describe(new(TimerAnnouncementKind.FocusStarted, 2, 4), t));
        Assert.Equal("Break", TimerAnnouncementText.Describe(new(TimerAnnouncementKind.BreakStarted, 1, 4), t));
        Assert.Equal("5 minutes left", TimerAnnouncementText.Describe(new(TimerAnnouncementKind.FiveMinutesLeft, 1, 4), t));
        Assert.Equal("1 minute left", TimerAnnouncementText.Describe(new(TimerAnnouncementKind.OneMinuteLeft, 1, 4), t));
    }
}

/// <summary>MainLayout hosts the one live region and the timer announcer, so the announcements work on any page.</summary>
[Collection(LocalDateStateCollection.Name)]
public class MainLayoutTimerAnnouncementTests : ConsentBunitTest
{
    private readonly string _language = LocalDate.Language;

    private async Task<IRenderedComponent<MainLayout>> RenderLayoutAsync()
    {
        var server = new ScriptedServer();
        AiConsentFixtures.Register(Ctx, server);
        var js = new StubJSRuntime();
        var tokens = new SessionTokenStore(js);
        await tokens.SetTokenAsync("session");
        Services.AddSingleton(tokens);
        Services.AddSingleton<INativeAppAuth>(new NoNativeAppAuth());
        Services.AddSingleton<INativePush>(new NoNativePush());
        Services.AddSingleton<INativeTelemetry>(new NoNativeTelemetry());
        Services.AddSingleton<IClientPlatform>(new BrowserClientPlatform());
        Services.AddScoped<NotificationService>();
        Services.AddScoped<TelemetryService>();
        Services.AddScoped<LocalDateNames>();
        Services.AddScoped<TimerService>();
        Services.AddScoped<TimerAnnouncer>();
        Services.AddSingleton<IFileDownloadService>(new RecordingFileDownloads());
        Services.AddSingleton<IServerLinks>(new HttpServerLinks(new HttpClient { BaseAddress = new Uri("https://studylife.test/") }));
        return Render<MainLayout>(p => p.Add(c => c.Body, (RenderFragment)(b => b.AddContent(0, "page"))));
    }

    [Fact]
    public async Task TheLayoutHostsExactlyOneSharedPoliteRegion_AndTheTimerAnnouncer()
    {
        try
        {
            var cut = await RenderLayoutAsync();

            cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindComponents<TimerAnnouncerHost>()));
            Assert.Single(cut.FindAll("[data-live-region=polite]"));
            Assert.Single(cut.FindAll("[data-live-region=assertive]"));
        }
        finally
        {
            LocalDate.Language = _language;
        }
    }

    [Fact]
    public async Task APhaseChange_ReachesTheLayoutsPoliteRegion_WithoutTheFocusPage()
    {
        try
        {
            var cut = await RenderLayoutAsync();
            var timer = Ctx.Services.GetRequiredService<TimerService>();
            cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindComponents<TimerAnnouncerHost>()));

            timer.LoadMode(new TimerMode { Id = 1, Name = "Short", Emoji = "T", FocusMinutes = 0, BreakMinutes = 5, Rounds = 2 });
            timer.Start();

            cut.WaitForAssertion(
                () => Assert.False(string.IsNullOrWhiteSpace(cut.Find("[data-live-region=polite]").TextContent)),
                TimeSpan.FromSeconds(6));
            timer.Reset();
        }
        finally
        {
            LocalDate.Language = _language;
        }
    }
}
