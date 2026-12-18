// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using Bunit;
using Microsoft.Extensions.DependencyInjection;
using StudyLife.Client.Components.Setup;
using StudyLife.Client.Services;
using StudyLife.Shared;

namespace StudyLife.Client.Tests;

/// <summary>
/// The "Connected services" area of Setup: ConnectedServicesView decides every state, the cards only
/// render it. Texts render as their keys here (see AiConsentFixtures.Register), so the assertions name
/// the key a state must show.
/// </summary>
public class ConnectedServicesTests : ConsentBunitTest
{
    private sealed class FakeNativeAuth(string? host) : INativeAppAuth
    {
        public bool IsAvailable => host is not null;
        public Task<string?> AuthenticateAsync(string startPage) => Task.FromResult<string?>(null);
        public string? ServerHost => host;
        public Task ChangeServerAsync() => Task.CompletedTask;
    }

    /// <summary>An app shell's INativePush as it is written today: without the relay status member.
    /// It must keep compiling, and answer "not applicable" through the interface's default.</summary>
    private sealed class ShellWithoutRelayStatus : INativePush
    {
        public bool IsAvailable => true;
        public Task<bool> RegisterAsync() => Task.FromResult(true);
        public Task<string?> GetEndpointHashAsync() => Task.FromResult<string?>(null);
    }

    private sealed class ShellWithRelayStatus(NativeRelayStatus status, bool pushAvailable = true) : INativePush
    {
        public bool IsAvailable => pushAvailable;
        public Task<bool> RegisterAsync() => Task.FromResult(true);
        public Task<string?> GetEndpointHashAsync() => Task.FromResult<string?>(null);
        public Task<NativeRelayStatus> GetRelayStatusAsync() => Task.FromResult(status);
    }

    private sealed class ThrowingShell : INativePush
    {
        public bool IsAvailable => true;
        public Task<bool> RegisterAsync() => Task.FromResult(true);
        public Task<string?> GetEndpointHashAsync() => Task.FromResult<string?>(null);
        public Task<NativeRelayStatus> GetRelayStatusAsync() => throw new InvalidOperationException("shell");
    }

    private const string ServerId = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

    private static SystemCapabilitiesResponseDto Capabilities(
        bool relay, List<string>? types = null, bool ai = false, AiProviderInfoDto? provider = null, bool alexa = false) => new()
        {
            Alexa = alexa,
            AiAvailable = ai,
            AiProvider = provider,
            PushRelay = relay
                ? new PushRelayCapabilityDto
                {
                    Enabled = true,
                    AppId = "studyatrium",
                    Contract = "relay.v1",
                    ServerId = ServerId,
                    Types = types ?? [ConnectedServicesView.AlertType, ConnectedServicesView.LiveActivityType],
                }
                : null,
        };

    private const string ServerAddress = "https://studylife.test/";

    private IRenderedComponent<SetupConnectedServices> RenderArea(
        SystemCapabilitiesResponseDto? capabilities, INativePush push, string? host = null,
        List<ClientApiKeyListItemDto>? keys = null, ScriptedServer? server = null)
    {
        server ??= new ScriptedServer();
        if (capabilities is not null) server.OnJson("GET api/system/capabilities", capabilities);
        if (keys is not null) server.OnJson("GET api/auth/client-keys", keys);
        AiConsentFixtures.Register(Ctx, server);
        RegisterShell(host, push);
        return Render<SetupConnectedServices>();
    }

    private void RegisterShell(string? host, INativePush push)
    {
        Services.AddSingleton<INativeAppAuth>(new FakeNativeAuth(host));
        Services.AddSingleton(push);
        Services.AddSingleton<IServerLinks>(new HttpServerLinks(new HttpClient { BaseAddress = new Uri(ServerAddress) }));
    }

    private static ClientApiKeyListItemDto Key(int id, string clientId, int day) => new()
    {
        Id = id,
        ClientId = clientId,
        ClientName = clientId,
        CreatedAt = new DateTime(2026, 11, day, 10, 0, 0, DateTimeKind.Utc),
    };

    // ── ConnectedServicesView: the decisions ─────────────────────────────────────────────────

    [Fact]
    public void View_ServerWithoutRelayBlock_IsOff()
    {
        var view = ConnectedServicesView.From(Capabilities(relay: false), nativeApp: false, false, NativeRelayStatus.NotApplicable);

        Assert.False(view.Relay.ServerUsesRelay);
        Assert.False(view.Relay.Alerts);
        Assert.Null(view.Relay.ServerId);
        Assert.Equal(RelayDeviceLine.Browser, view.Relay.Device);
        Assert.Equal(PushChannel.WebPush, view.Push);
    }

    [Fact]
    public void View_RelayDisabledOrWithoutTypes_CountsAsOff()
    {
        var disabled = Capabilities(relay: true);
        disabled.PushRelay!.Enabled = false;
        var noTypes = Capabilities(relay: true, types: []);

        Assert.False(ConnectedServicesView.From(disabled, false, false, NativeRelayStatus.NotApplicable).Relay.ServerUsesRelay);
        Assert.False(ConnectedServicesView.From(noTypes, false, false, NativeRelayStatus.NotApplicable).Relay.ServerUsesRelay);
    }

    [Fact]
    public void View_ServerOn_ListsExactlyTheTypesItSends()
    {
        var view = ConnectedServicesView.From(
            Capabilities(relay: true, types: [ConnectedServicesView.AlertType, ConnectedServicesView.BackgroundType]),
            false, false, NativeRelayStatus.NotApplicable);

        Assert.True(view.Relay.ServerUsesRelay);
        Assert.True(view.Relay.Alerts);
        Assert.False(view.Relay.LiveActivities);
        Assert.True(view.Relay.Background);
        Assert.Equal(ServerId, view.Relay.ServerId);
    }

    [Theory]
    [InlineData(NativeRelayState.Registered, RelayDeviceLine.Registered, PushChannel.AppleViaRelay)]
    [InlineData(NativeRelayState.Pending, RelayDeviceLine.Pending, PushChannel.AppleViaRelay)]
    [InlineData(NativeRelayState.Failed, RelayDeviceLine.Failed, PushChannel.AppleViaRelay)]
    [InlineData(NativeRelayState.DeviceNotSupported, RelayDeviceLine.DeviceNotSupported, PushChannel.AppleViaRelay)]
    [InlineData(NativeRelayState.NotOffered, RelayDeviceLine.NotOffered, PushChannel.AppleViaRelay)]
    [InlineData(NativeRelayState.NotApplicable, RelayDeviceLine.Unknown, PushChannel.AppleViaRelay)]
    public void View_AppOnARelayServer_ShowsWhatTheDeviceReports(
        NativeRelayState state, RelayDeviceLine line, PushChannel channel)
    {
        var since = new DateTimeOffset(2026, 12, 1, 9, 30, 0, TimeSpan.Zero);

        var view = ConnectedServicesView.From(Capabilities(relay: true), nativeApp: true, true, new NativeRelayStatus(state, since));

        Assert.Equal(line, view.Relay.Device);
        Assert.Equal(channel, view.Push);
        // "Since" belongs to a registration only.
        Assert.Equal(state == NativeRelayState.Registered ? since : null, view.Relay.DeviceSince);
    }

    [Theory]
    [InlineData("rejected:bad_attestation", "rejected:bad_attestation")]
    [InlineData("retry:relay", "retry:relay")]
    [InlineData("rate_limited", "rate_limited")]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("Rejected:Bad", null)]
    [InlineData("two words", null)]
    [InlineData("<script>", null)]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", null)]
    public void View_AppOnARelayServer_ShowsOnlyAWellFormedDetailCode(string? detail, string? expected)
    {
        var view = ConnectedServicesView.From(
            Capabilities(relay: true), nativeApp: true, true, new NativeRelayStatus(NativeRelayState.Failed, null, detail));

        Assert.Equal(expected, view.Relay.Detail);
    }

    [Fact]
    public void View_DetailIsNotShownWithoutTheDeviceLine()
    {
        var failed = new NativeRelayStatus(NativeRelayState.Failed, null, "retry:relay");

        Assert.Null(ConnectedServicesView.From(Capabilities(relay: false), nativeApp: true, true, failed).Relay.Detail);
        Assert.Null(ConnectedServicesView.From(Capabilities(relay: true), nativeApp: false, false, failed).Relay.Detail);
    }

    [Fact]
    public void View_AppOnAServerWithoutRelay_HidesTheDeviceLine()
    {
        var view = ConnectedServicesView.From(
            Capabilities(relay: false), nativeApp: true, true, new NativeRelayStatus(NativeRelayState.NotOffered));

        Assert.Equal(RelayDeviceLine.Hidden, view.Relay.Device);
        // No direct way any more: a server without the relay sends the app nothing.
        Assert.Equal(PushChannel.Unavailable, view.Push);
    }

    [Fact]
    public void View_AppWithoutPush_SaysUnavailable()
    {
        var view = ConnectedServicesView.From(
            Capabilities(relay: true), nativeApp: true, nativePushAvailable: false,
            new NativeRelayStatus(NativeRelayState.DeviceNotSupported));

        Assert.Equal(PushChannel.Unavailable, view.Push);
    }

    [Fact]
    public void View_AiAddon_EveryState()
    {
        AiAddonState Ai(SystemCapabilitiesResponseDto c) =>
            ConnectedServicesView.From(c, false, false, NativeRelayStatus.NotApplicable).Ai;

        Assert.Equal(AiAddonState.NotConfigured, Ai(Capabilities(relay: false)));
        Assert.Equal(AiAddonState.ProviderUnknown, Ai(Capabilities(relay: false, ai: true)));
        Assert.Equal(AiAddonState.ExternalProviders,
            Ai(Capabilities(relay: false, ai: true, provider: new AiProviderInfoDto { AnyExternal = true })));
        Assert.Equal(AiAddonState.LocalOnly,
            Ai(Capabilities(relay: false, ai: true, provider: new AiProviderInfoDto { AnyExternal = false })));
    }

    // ── INativePush: the browser default and the app's compatibility ─────────────────────────

    [Fact]
    public async Task Browser_ReportsNotApplicable()
    {
        var status = await new NoNativePush().GetRelayStatusAsync();

        Assert.Equal(NativeRelayState.NotApplicable, status.State);
        Assert.Null(status.Since);
    }

    [Fact]
    public async Task AShellWithoutTheNewMember_GetsTheDefault()
    {
        INativePush shell = new ShellWithoutRelayStatus();

        Assert.Same(NativeRelayStatus.NotApplicable, await shell.GetRelayStatusAsync());
    }

    [Fact]
    public void RelayStates_KeepTheirWireValues()
    {
        // The app compiles the client in at a pinned tag: values may only be appended, never renumbered.
        Assert.Equal(
            new[] { 0, 1, 2, 3, 4, 5 },
            Enum.GetValues<NativeRelayState>().Select(v => (int)v));
        Assert.Equal(
            new[] { "NotApplicable", "NotOffered", "DeviceNotSupported", "Pending", "Registered", "Failed" },
            Enum.GetNames<NativeRelayState>());
    }

    // ── The cards ────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void ServerOff_TheRelayCardSaysSoAndOffersNoToggle()
    {
        var cut = RenderArea(Capabilities(relay: false), new NoNativePush());

        var card = cut.WaitForElement("#push-relay");
        Assert.Contains("RelayOff", card.TextContent);
        Assert.Contains("StateOff", card.QuerySelector(".service-state")!.TextContent);
        Assert.Contains("service-state-off", card.QuerySelector(".service-state")!.ClassName);
        Assert.Null(card.QuerySelector(".service-chips"));
        Assert.Contains("RelayOperator", card.TextContent);
        Assert.Empty(card.QuerySelectorAll("input"));
        // The browser line (Web Push needs no relay) is there either way.
        Assert.Contains("RelayDeviceBrowser", card.QuerySelector(".relay-device")!.TextContent);
    }

    [Fact]
    public void ServerOn_InTheBrowser_ShowsTypesAndThatWebPushNeedsNoRelay()
    {
        var cut = RenderArea(Capabilities(relay: true), new NoNativePush());

        var card = cut.WaitForElement("#push-relay");
        Assert.Contains("RelayOn", card.QuerySelector(".service-lead")!.TextContent);
        Assert.Contains("service-state-on", card.QuerySelector(".service-state")!.ClassName);
        Assert.Equal("push-relay-types", card.QuerySelector(".service-chips")!.GetAttribute("aria-labelledby"));
        var types = card.QuerySelectorAll(".service-chips li").Select(li => li.TextContent.Trim()).ToList();
        Assert.Equal(new[] { "RelayTypeAlert", "RelayTypeLiveActivity" }, types);
        Assert.Contains("RelayDeviceBrowser", card.QuerySelector(".relay-device")!.TextContent);
        Assert.Contains("PushWeb", cut.Find("#connected-services").TextContent);
    }

    [Theory]
    [InlineData(NativeRelayState.Registered, "RelayDeviceRegistered", "relay-dot-ok")]
    [InlineData(NativeRelayState.Pending, "RelayDevicePending", "relay-dot-wait")]
    [InlineData(NativeRelayState.Failed, "RelayDeviceFailed", "relay-dot-fail")]
    [InlineData(NativeRelayState.DeviceNotSupported, "RelayDeviceNotSupported", "relay-dot-neutral")]
    [InlineData(NativeRelayState.NotOffered, "RelayDeviceNotOffered", "relay-dot-neutral")]
    [InlineData(NativeRelayState.NotApplicable, "RelayDeviceUnknown", "relay-dot-neutral")]
    public void ServerOn_InTheApp_ShowsThisDevicesState(NativeRelayState state, string key, string tone)
    {
        var cut = RenderArea(Capabilities(relay: true), new ShellWithRelayStatus(new NativeRelayStatus(state)), "studylife.example.com");

        var device = cut.WaitForElement("#push-relay .relay-device");
        Assert.Equal(key, device.QuerySelector("dd span:not(.relay-dot)")!.TextContent.Trim());
        Assert.Contains(tone, device.QuerySelector(".relay-dot")!.ClassName);
        Assert.Equal("true", device.QuerySelector(".relay-dot")!.GetAttribute("aria-hidden"));
    }

    [Fact]
    public void ServerOn_InTheApp_ARegistrationWithATimeSaysSince()
    {
        var since = new DateTimeOffset(2026, 12, 1, 9, 30, 0, TimeSpan.Zero);
        var cut = RenderArea(Capabilities(relay: true),
            new ShellWithRelayStatus(new NativeRelayStatus(NativeRelayState.Registered, since)), "studylife.example.com");

        Assert.Contains("RelayDeviceRegisteredSince", cut.WaitForElement("#push-relay .relay-device").TextContent);
        Assert.Contains("PushAppleRelay", cut.Find("#connected-services").TextContent);
    }

    [Fact]
    public void ServerOff_InTheApp_ShowsNoDeviceLine()
    {
        var cut = RenderArea(Capabilities(relay: false),
            new ShellWithRelayStatus(new NativeRelayStatus(NativeRelayState.NotOffered)), "studylife.example.com");

        var card = cut.WaitForElement("#push-relay");
        Assert.Null(card.QuerySelector(".relay-device"));
        Assert.Contains("PushUnavailable", cut.Find("#connected-services").TextContent);
    }

    [Fact]
    public void AShellThatFails_StillShowsTheCards()
    {
        var cut = RenderArea(Capabilities(relay: true), new ThrowingShell(), "studylife.example.com");

        Assert.Contains("RelayDeviceUnknown", cut.WaitForElement("#push-relay .relay-device").TextContent);
    }

    [Fact]
    public void TheServerSwitchLivesInTheOverview_InTheAppOnly()
    {
        var app = RenderArea(Capabilities(relay: false), new NoNativePush(), "studylife.example.com");
        Assert.Contains("ServerConnectedTo", app.WaitForElement("#connected-services #native-server").TextContent);
    }

    [Fact]
    public void InTheBrowser_NoServerRow()
    {
        var cut = RenderArea(Capabilities(relay: false), new NoNativePush());

        cut.WaitForElement("#connected-services");
        Assert.Empty(cut.FindAll("#native-server"));
    }

    [Fact]
    public void CapabilitiesUnavailable_SaysSoAndShowsNoRelayClaim()
    {
        var cut = RenderArea(null, new NoNativePush());

        var status = cut.WaitForElement("#connected-services [role=status]");
        Assert.Contains("LoadFailed", status.TextContent);
        Assert.Empty(cut.FindAll("#push-relay"));
    }

    [Fact]
    public void Privacy_IsBehindARealButton_AndHoldsTheServerIdForSupport()
    {
        var cut = RenderArea(Capabilities(relay: true), new NoNativePush());
        var button = cut.WaitForElement("#push-relay button");
        var panel = cut.Find("#push-relay-privacy");

        Assert.Equal("false", button.GetAttribute("aria-expanded"));
        Assert.Equal("push-relay-privacy", button.GetAttribute("aria-controls"));
        Assert.True(panel.HasAttribute("hidden"));
        // The server id appears nowhere outside the details.
        Assert.DoesNotContain(ServerId, cut.Find("#push-relay .service-head").TextContent);

        button.Click();

        cut.WaitForAssertion(() =>
        {
            Assert.Equal("true", cut.Find("#push-relay button").GetAttribute("aria-expanded"));
            Assert.False(cut.Find("#push-relay-privacy").HasAttribute("hidden"));
        });
        var details = cut.Find("#push-relay-privacy");
        Assert.Equal(4, details.QuerySelectorAll("li").Length);
        Assert.Contains("RelayPrivacyLiveActivity", details.TextContent);
        Assert.Equal(ServerId, details.QuerySelector(".relay-server-id code")!.TextContent);
    }

    [Fact]
    public void EveryCard_IsALabelledSectionWithAHeading()
    {
        var cut = RenderArea(Capabilities(relay: true), new NoNativePush());
        cut.WaitForElement("#alexa");

        foreach (var section in cut.FindAll("section.setup-section"))
        {
            var labelledBy = section.GetAttribute("aria-labelledby");
            Assert.False(string.IsNullOrEmpty(labelledBy));
            var heading = cut.Find($"#{labelledBy}");
            Assert.Equal("H2", heading.TagName);
            Assert.False(string.IsNullOrWhiteSpace(heading.TextContent));
        }
        Assert.Equal(3, cut.FindAll("section.setup-section").Count);
    }

    [Fact]
    public void ABundledOverview_IsUsedWithoutAnExtraRequest()
    {
        var server = new ScriptedServer();
        AiConsentFixtures.Register(Ctx, server);
        RegisterShell(null, new NoNativePush());
        var overview = new SetupOverviewDto
        {
            Capabilities = Capabilities(relay: true, alexa: true),
            ClientKeys = [Key(7, BuiltInClientIds.Alexa, 2)],
        };

        var cut = Render<SetupConnectedServices>(p => p
            .Add(c => c.Overview, overview)
            .Add(c => c.OverviewTask, Task.FromResult<SetupOverviewDto?>(overview)));

        Assert.Contains("RelayOn", cut.WaitForElement("#push-relay .service-lead").TextContent);
        Assert.Single(cut.FindAll("#alexa .alexa-link"));
        Assert.Equal(0, server.Count("GET api/system/capabilities"));
        Assert.Equal(0, server.Count("GET api/auth/client-keys"));
    }

    // ── Alexa ────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void AlexaView_TakesOnlyTheBuiltInClientsKeys_OldestFirst()
    {
        var view = AlexaSkillView.From(true,
        [
            Key(3, BuiltInClientIds.Alexa, 20),
            Key(1, "studylife-alexa", 1), // the old skill's hand-registered client stays an add-on
            Key(2, BuiltInClientIds.Alexa, 5),
            Key(4, "studylife-telegram", 2),
        ]);

        Assert.True(view.Offered);
        Assert.Equal(new[] { 2, 3 }, view.Links.Select(l => l.Id));
        Assert.Empty(AlexaSkillView.From(false, null).Links);
    }

    [Fact]
    public void AlexaView_CoversEveryAccessAreaOnce()
    {
        Assert.Equal(Enum.GetValues<AlexaAccess>().Order(), AlexaSkillView.Access.Order());
    }

    [Theory]
    [InlineData(true, "AlexaRowOn")]
    [InlineData(false, "AlexaRowOff")]
    public void Overview_HasAnAlexaRow(bool alexa, string key)
    {
        var cut = RenderArea(Capabilities(relay: false, alexa: alexa), new NoNativePush());

        var row = cut.WaitForElement("#connected-services #alexa-row");
        Assert.Contains("RowAlexa", row.QuerySelector("dt")!.TextContent);
        Assert.Equal(key, row.QuerySelector("dd")!.TextContent.Trim());
    }

    [Fact]
    public void AlexaOn_WithoutLinks_ShowsTheAccessAndHowToLinkWithThisServersAddress()
    {
        var cut = RenderArea(Capabilities(relay: false, alexa: true), new NoNativePush(), keys: []);

        var card = cut.WaitForElement("#alexa");
        Assert.Contains("service-state-on", card.QuerySelector(".service-state")!.ClassName);
        Assert.Contains("AlexaOn", card.QuerySelector(".service-lead")!.TextContent);
        Assert.Equal("alexa-types", card.QuerySelector(".service-chips")!.GetAttribute("aria-labelledby"));
        Assert.Equal(
            new[] { "AlexaAccessCourses", "AlexaAccessTimer", "AlexaAccessStudyTime", "AlexaAccessCourseGoals", "AlexaAccessStudyPrograms", "AlexaAccessNotes" },
            card.QuerySelectorAll(".service-chips li").Select(li => li.TextContent.Trim()));
        Assert.Contains("AlexaNoLinks", card.TextContent);
        Assert.Equal(ServerAddress, card.QuerySelector(".alexa-howto .alexa-address")!.TextContent);
        Assert.Contains("AlexaOperator", card.QuerySelector(".service-operator")!.TextContent);
        Assert.Null(card.QuerySelector(".alexa-off-note"));
    }

    [Fact]
    public void AlexaOn_ListsOneRowPerLinkedAccount_WithAnUnlinkButtonEach()
    {
        var cut = RenderArea(Capabilities(relay: false, alexa: true), new NoNativePush(),
            keys: [Key(1, BuiltInClientIds.Alexa, 2), Key(2, BuiltInClientIds.Alexa, 9), Key(3, "studylife-cli", 3)]);

        var card = cut.WaitForElement("#alexa");
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("#alexa .alexa-link").Count));
        Assert.Equal("alexa-links-title", card.QuerySelector(".alexa-links")!.GetAttribute("aria-labelledby"));
        Assert.Equal("H3", cut.Find("#alexa-links-title").TagName);
        foreach (var button in cut.FindAll("#alexa .alexa-link button"))
        {
            Assert.Equal("button", button.GetAttribute("type"));
            Assert.False(string.IsNullOrEmpty(button.GetAttribute("aria-label")));
        }
        Assert.Null(card.QuerySelector(".alexa-howto"));
    }

    [Fact]
    public void AlexaOff_SaysSo_KeepsTheLinksRevocable_AndExplainsTheyDoNotWork()
    {
        var cut = RenderArea(Capabilities(relay: false, alexa: false), new NoNativePush(),
            keys: [Key(1, BuiltInClientIds.Alexa, 2)]);

        var card = cut.WaitForElement("#alexa");
        Assert.Contains("service-state-off", card.QuerySelector(".service-state")!.ClassName);
        Assert.Contains("AlexaOff", card.QuerySelector(".service-lead")!.TextContent);
        Assert.Null(card.QuerySelector(".service-chips"));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("#alexa .alexa-link")));
        Assert.Contains("AlexaOffLinks", cut.Find("#alexa .alexa-off-note").TextContent);
        Assert.Empty(cut.FindAll("#alexa .alexa-howto"));
    }

    [Fact]
    public void AlexaUnlink_AsksFirst_ThenRevokesThatKeyOnly()
    {
        var server = new ScriptedServer();
        server.On("DELETE api/auth/client-keys/2", _ => new HttpResponseMessage(System.Net.HttpStatusCode.NoContent));
        var cut = RenderArea(Capabilities(relay: false, alexa: true), new NoNativePush(),
            keys: [Key(1, BuiltInClientIds.Alexa, 2), Key(2, BuiltInClientIds.Alexa, 9)], server: server);
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("#alexa .alexa-link").Count));

        cut.FindAll("#alexa .alexa-link button")[1].Click();

        // Nothing is revoked before the confirmation.
        Assert.Equal(0, server.Count("DELETE api/auth/client-keys/2"));
        var dialog = cut.WaitForElement("dialog");
        Assert.Contains("AlexaUnlinkConfirmText", dialog.TextContent);

        dialog.QuerySelector(".modal-footer .btn-danger")!.Click();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("#alexa .alexa-link")));
        Assert.Equal(1, server.Count("DELETE api/auth/client-keys/2"));
        Assert.Equal(0, server.Count("DELETE api/auth/client-keys/1"));
        Assert.Empty(cut.FindAll("dialog"));
    }

    [Fact]
    public void AlexaUnlink_Failing_KeepsTheRowAndSaysSo()
    {
        var server = new ScriptedServer();
        server.On("DELETE api/auth/client-keys/1", _ => new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError));
        var cut = RenderArea(Capabilities(relay: false, alexa: true), new NoNativePush(),
            keys: [Key(1, BuiltInClientIds.Alexa, 2)], server: server);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("#alexa .alexa-link")));

        cut.Find("#alexa .alexa-link button").Click();
        cut.WaitForElement("dialog .modal-footer .btn-danger").Click();

        cut.WaitForAssertion(() => Assert.Contains("AlexaUnlinkFailed", cut.Find("#alexa").TextContent));
        Assert.Single(cut.FindAll("#alexa .alexa-link"));
    }

    [Fact]
    public void AlexaPrivacy_IsBehindARealButton_AndLinksTheVoiceBridgeSection()
    {
        var cut = RenderArea(Capabilities(relay: false, alexa: true), new NoNativePush());
        var button = cut.WaitForElement("#alexa > button");

        Assert.Equal("false", button.GetAttribute("aria-expanded"));
        Assert.Equal("alexa-privacy", button.GetAttribute("aria-controls"));
        Assert.True(cut.Find("#alexa-privacy").HasAttribute("hidden"));

        button.Click();

        cut.WaitForAssertion(() => Assert.False(cut.Find("#alexa-privacy").HasAttribute("hidden")));
        var details = cut.Find("#alexa-privacy");
        Assert.Equal(new[] { "AlexaPrivacyAmazon", "AlexaPrivacyBridge", "AlexaPrivacyServer" },
            details.QuerySelectorAll("li").Select(li => li.TextContent.Trim()));
        Assert.EndsWith("#voice-bridge", details.QuerySelector("a")!.GetAttribute("href"));
        Assert.StartsWith("https://legal.lktec.org/", details.QuerySelector("a")!.GetAttribute("href"));
    }

    [Fact]
    public void AlexaCard_NotesTheTermsOfUse_WhileTheServerOffersTheSkill()
    {
        var cut = RenderArea(Capabilities(relay: false, alexa: true), new NoNativePush());
        var note = cut.WaitForElement("#alexa .alexa-terms-note");

        Assert.Contains("AlexaTermsNote", note.TextContent);
        var link = note.QuerySelector("a")!;
        Assert.Equal("TermsLink", link.TextContent.Trim());
        Assert.Contains(link.GetAttribute("href"), new[] { TermsOfUseLink.German, TermsOfUseLink.English });
        Assert.Equal("_blank", link.GetAttribute("target"));
        Assert.Contains("noopener", link.GetAttribute("rel"));
    }

    [Fact]
    public void AlexaCard_WithoutTheSkill_HasNoTermsNote()
    {
        var cut = RenderArea(Capabilities(relay: false, alexa: false), new NoNativePush());
        cut.WaitForElement("#alexa");

        Assert.Empty(cut.FindAll("#alexa .alexa-terms-note"));
    }

    [Fact]
    public void RelayCard_NotesTheTermsOfUse_WhileTheServerUsesTheRelay()
    {
        var cut = RenderArea(Capabilities(relay: true), new NoNativePush());
        var note = cut.WaitForElement("#push-relay .relay-terms-note");

        Assert.Contains("RelayTermsNote", note.TextContent);
        Assert.Contains(note.QuerySelector("a")!.GetAttribute("href"), new[] { TermsOfUseLink.German, TermsOfUseLink.English });
    }

    [Fact]
    public void RelayCard_WithoutTheRelay_HasNoTermsNote()
    {
        var cut = RenderArea(Capabilities(relay: false), new NoNativePush());
        cut.WaitForElement("#push-relay");

        Assert.Empty(cut.FindAll("#push-relay .relay-terms-note"));
    }

    [Theory]
    [InlineData("de", "https://legal.lktec.org/studyatrium/#voice-bridge")]
    [InlineData("en", "https://legal.lktec.org/en/studyatrium/#voice-bridge")]
    [InlineData("fr", "https://legal.lktec.org/en/studyatrium/#voice-bridge")]
    public void VoiceBridgePolicyLink_FollowsTheLanguage(string language, string expected)
    {
        Assert.Equal(expected, PrivacyPolicyLink.VoiceBridgeFor(language));
    }
}
