// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using StudyLife.Server.Auth;
using StudyLife.Server.Data;
using StudyLife.Server.Services;
using StudyLife.Shared;

namespace StudyLife.Server.Tests;

/// <summary>GET /api/settings/reminders: the narrow, publicly grantable read of the two reminder
/// settings (Settings.GetReminders). Own class/factory because it writes the settings row.</summary>
public class SettingsRemindersEndpointTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory;
    private readonly HttpClient _session;

    public SettingsRemindersEndpointTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
        _session = factory.CreateClient();
    }

    private async Task<string> SeedClientKeyAsync(string grantedScopes)
    {
        var key = Guid.NewGuid().ToString("N");
        await _factory.WithDbAsync(async db =>
        {
            db.ClientApiKeys.Add(new ClientApiKeyEntity
            {
                AuthUserId = 1,
                ClientId = "reminder-addon",
                GrantedScopes = grantedScopes,
                KeyHash = AuthSessionService.HashToken(key),
                CreatedAt = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        });
        return key;
    }

    [Fact]
    public void TheScope_IsPubliclyGrantable_ButFullSettingsGetIsNot()
    {
        Assert.Contains(new ApiKeyScopes.Endpoint("Settings", "GetReminders"), ApiKeyScopes.PubliclyGrantable);
        Assert.DoesNotContain(new ApiKeyScopes.Endpoint("Settings", "Get"), ApiKeyScopes.PubliclyGrantable);
    }

    [Fact]
    public async Task Get_ReturnsTheUsersValues_AndNothingElse()
    {
        var settings = await _session.GetFromJsonAsync<UserSettingsDto>("/api/settings");
        settings!.SessionReminderMinutes = "60,15";
        settings.SessionRemindersEnabled = false;
        Assert.Equal(HttpStatusCode.OK, (await _session.PutAsJsonAsync("/api/settings", settings)).StatusCode);

        var response = await _session.GetAsync("/api/settings/reminders");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var names = json.RootElement.EnumerateObject().Select(p => p.Name).OrderBy(n => n).ToArray();
        Assert.Equal(["sessionReminderMinutes", "sessionRemindersEnabled"], names);
        Assert.Equal("60,15", json.RootElement.GetProperty("sessionReminderMinutes").GetString());
        Assert.False(json.RootElement.GetProperty("sessionRemindersEnabled").GetBoolean());
    }

    [Fact]
    public async Task Get_AfterASettingsWrite_SeesTheNewValues()
    {
        var settings = await _session.GetFromJsonAsync<UserSettingsDto>("/api/settings");
        settings!.SessionReminderMinutes = "30";
        settings.SessionRemindersEnabled = true;
        await _session.PutAsJsonAsync("/api/settings", settings);
        Assert.Equal("30", (await _session.GetFromJsonAsync<ReminderSettingsDto>("/api/settings/reminders"))!.SessionReminderMinutes);

        settings = await _session.GetFromJsonAsync<UserSettingsDto>("/api/settings");
        settings!.SessionReminderMinutes = "45,5";
        await _session.PutAsJsonAsync("/api/settings", settings);

        var after = await _session.GetFromJsonAsync<ReminderSettingsDto>("/api/settings/reminders");
        Assert.Equal("45,5", after!.SessionReminderMinutes);
        Assert.True(after.SessionRemindersEnabled);
    }

    [Fact]
    public async Task ApiKeyWithoutTheScope_Gets403()
    {
        var key = await SeedClientKeyAsync("Courses.GetAll");
        using var addon = ApiKeyTestHelpers.CreateClientWithKey(_factory, key);

        Assert.Equal(HttpStatusCode.Forbidden, (await addon.GetAsync("/api/settings/reminders")).StatusCode);
    }

    [Fact]
    public async Task ApiKeyWithTheScope_Gets200_ButStillNotTheFullSettings()
    {
        var key = await SeedClientKeyAsync("Settings.GetReminders");
        using var addon = ApiKeyTestHelpers.CreateClientWithKey(_factory, key);

        var response = await addon.GetAsync("/api/settings/reminders");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(await response.Content.ReadFromJsonAsync<ReminderSettingsDto>());
        Assert.Equal(HttpStatusCode.Forbidden, (await addon.GetAsync("/api/settings")).StatusCode);
    }
}
