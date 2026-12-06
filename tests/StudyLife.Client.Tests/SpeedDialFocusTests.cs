// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using StudyLife.Client.Services;
using StudyLife.Client.Shared;

namespace StudyLife.Client.Tests;

/// <summary>
/// Focus after a dialog that was opened from the speed dial (the floating menu button in MainLayout).
/// The menu item that opened the dialog leaves the page together with the menu, so it cannot be the
/// place focus returns to: the speed dial focuses its main button first, and ModalDialog (which returns
/// focus to whatever had it when it opened) then returns there. What the browser does with the focus
/// call itself is covered by the device test; here it is the order of the calls that matters.
/// </summary>
// MainLayout sets the static LocalDate.Language while it starts, which other tests read: this class
// runs in their collection (never in parallel with them) and puts the language back.
[Collection(LocalDateStateCollection.Name)]
public class SpeedDialFocusTests : ConsentBunitTest
{
    private readonly string _language = LocalDate.Language;

    private const string FocusCall = "Blazor._internal.domWrapper.focus";
    private const string OpenCall = "studylifeModal.open";

    private async Task<IRenderedComponent<MainLayout>> RenderLayoutAsync()
    {
        var server = new ScriptedServer();
        var state = AiConsentFixtures.Register(Ctx, server);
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

    // Search, device manager and passkey manager (the language entry opens a popup, not a dialog).
    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task ADialogOpenedFromTheSpeedDial_GetsTheMainButtonAsItsOpener(int action)
    {
        try
        {
            await AssertMainButtonIsTheOpenerAsync(action);
        }
        finally
        {
            LocalDate.Language = _language;
        }
    }

    // Accessibility PR 6: the main button is a disclosure and the language list is a group of pressed buttons.
    [Fact]
    public async Task TheMainButtonExposesWhetherTheMenuIsOpen_AndTheLanguageListWhichOneIsChosen()
    {
        try
        {
            var cut = await RenderLayoutAsync();
            var main = cut.WaitForElement("button.fab-main");
            Assert.Equal("false", main.GetAttribute("aria-expanded"));

            main.Click();
            cut.WaitForElement("button.fab-action");
            main = cut.Find("button.fab-main");
            Assert.Equal("true", main.GetAttribute("aria-expanded"));
            Assert.Equal("fab-actions", main.GetAttribute("aria-controls"));
            Assert.NotEmpty(cut.FindAll("#fab-actions"));

            cut.FindAll("button.fab-action")[1].Click(); // the language entry opens the list
            cut.WaitForElement(".fab-lang-popup");
            main = cut.Find("button.fab-main");
            Assert.Equal("true", main.GetAttribute("aria-expanded"));
            Assert.Equal("fab-lang-popup", main.GetAttribute("aria-controls"));
            Assert.Equal("group", cut.Find(".fab-lang-popup").GetAttribute("role"));
            var pressed = cut.FindAll("button.lang-option").Where(b => b.GetAttribute("aria-pressed") == "true").ToList();
            Assert.Single(pressed);
            Assert.True(pressed[0].ClassList.Contains("active"));
            Assert.All(cut.FindAll(".lang-flag"), f => Assert.Equal("true", f.GetAttribute("aria-hidden")));
        }
        finally
        {
            LocalDate.Language = _language;
        }
    }

    private async Task AssertMainButtonIsTheOpenerAsync(int action)
    {
        var cut = await RenderLayoutAsync();
        var main = cut.WaitForElement("button.fab-main");
        main.Click();

        cut.WaitForElement("button.fab-action");
        cut.FindAll("button.fab-action")[action].Click();

        cut.WaitForAssertion(() => Assert.Contains(Ctx.JSInterop.Invocations, i => i.Identifier == OpenCall));
        var calls = Ctx.JSInterop.Invocations.ToList();
        var focus = calls.FindIndex(i => i.Identifier == FocusCall);
        var open = calls.FindIndex(i => i.Identifier == OpenCall);
        Assert.True(focus >= 0, "the main button was not focused");
        Assert.True(focus < open, "the main button must have focus before the dialog opens");
        // One focus call, and it is the dial: the dialog never has a menu item to take as its opener.
        Assert.Single(calls, i => i.Identifier == FocusCall);
        Assert.IsType<ElementReference>(calls[focus].Arguments[0]);
        // The menu closed in the same step, so the item that opened the dialog is gone.
        Assert.Empty(cut.FindAll(".fab-actions"));
    }
}
