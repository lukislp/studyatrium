// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Net;
using System.Net.Http.Json;
using StudyLife.Shared;

namespace StudyLife.Server.Tests;

/// <summary>
/// POST /api/auth/connect/cancel: the consent page's Cancel returns the browser to the client with
/// error=access_denied and its state (voice-bridge link.v1 section 5.1), and only to a redirect URI the
/// client registered - the same exact match Connect applies, so Cancel is never an open redirect.
/// </summary>
public class ConnectCancelTests : IClassFixture<CustomWebApplicationFactory>
{
    private const string ClientId = "studyatrium-alexa";
    private const string CallbackUri = "https://voice.studyatrium.app/oauth/callback";

    private readonly CustomWebApplicationFactory _factory;

    public ConnectCancelTests(CustomWebApplicationFactory factory) => _factory = factory;

    private static GenericConnectCancelRequestDto Request(string redirectUri, string state = "s", string clientId = ClientId) =>
        new() { ClientId = clientId, RedirectUri = redirectUri, State = state };

    [Fact]
    public async Task ARegisteredRedirectUri_GetsAccessDenied_AndTheExactState()
    {
        // Reserved characters and a length like the bridge's sealed state: it must come back byte for byte.
        var state = "a b&c=d/é" + new string('A', 1100);

        var response = await _factory.CreateClient().PostAsJsonAsync("/api/auth/connect/cancel", Request(CallbackUri, state));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var redirectTo = (await response.Content.ReadFromJsonAsync<GenericConnectResponseDto>())!.RedirectTo;
        Assert.StartsWith(CallbackUri + "?", redirectTo);
        var query = System.Web.HttpUtility.ParseQueryString(new Uri(redirectTo).Query);
        Assert.Equal("access_denied", query["error"]);
        Assert.Equal(state, query["state"]);
        Assert.Null(query["assertion"]);
    }

    [Fact]
    public async Task AnEmptyState_IsNotEchoed()
    {
        var response = await _factory.CreateClient().PostAsJsonAsync("/api/auth/connect/cancel", Request(CallbackUri, ""));

        var redirectTo = (await response.Content.ReadFromJsonAsync<GenericConnectResponseDto>())!.RedirectTo;
        Assert.Equal(CallbackUri + "?error=access_denied", redirectTo);
    }

    [Theory]
    [InlineData("https://voice.studyatrium.app/oauth/callback/")]
    [InlineData("https://voice.studyatrium.app/oauth/callback?x=1")]
    [InlineData("http://voice.studyatrium.app/oauth/callback")]
    [InlineData("https://voice.studyatrium.app.evil.test/oauth/callback")]
    [InlineData("https://evil.test/oauth/callback")]
    [InlineData("http://127.0.0.1:8123/oauth/callback")]
    [InlineData("")]
    public async Task AnUnregisteredRedirectUri_IsRefused(string redirectUri)
    {
        var response = await _factory.CreateClient().PostAsJsonAsync("/api/auth/connect/cancel", Request(redirectUri));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task AnUnknownClient_IsNotFound()
    {
        var response = await _factory.CreateClient().PostAsJsonAsync("/api/auth/connect/cancel",
            Request(CallbackUri, clientId: "no-such-client"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task WithoutASession_IsUnauthorized()
    {
        using var anon = ApiKeyTestHelpers.CreateClientWithKey(_factory, null);

        var response = await anon.PostAsJsonAsync("/api/auth/connect/cancel", Request(CallbackUri));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task AStateOverTheLimit_IsRefused()
    {
        var state = new string('A', GenericConnectRequestDto.MaxStateLength + 1);

        var response = await _factory.CreateClient().PostAsJsonAsync("/api/auth/connect/cancel", Request(CallbackUri, state));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
