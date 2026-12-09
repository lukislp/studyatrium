// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using StudyLife.Server.Configuration;
using StudyLife.Server.Data;
using StudyLife.Server.Services;
using StudyLife.Shared;

namespace StudyLife.Server.Tests;

/// <summary>The pure rule of the instance passkey policy (Passkeys__RequireDeviceBound).</summary>
public class PasskeyPolicyTests
{
    [Theory]
    [InlineData(false, false, PasskeyPolicyDecision.Accepted)]
    [InlineData(false, true, PasskeyPolicyDecision.Accepted)]
    [InlineData(true, false, PasskeyPolicyDecision.Accepted)]
    [InlineData(true, true, PasskeyPolicyDecision.DeviceBoundRequired)]
    public void Evaluate_RefusesOnlyBackupEligibleWhenDeviceBoundIsRequired(bool require, bool backupEligible, PasskeyPolicyDecision expected)
    {
        Assert.Equal(expected, PasskeyPolicy.Evaluate(require, backupEligible));
    }

    [Fact]
    public void DefaultOptions_AcceptEverything()
    {
        Assert.False(new PasskeyOptions().RequireDeviceBound);
        var policy = new PasskeyPolicy(new StaticMonitor(new PasskeyOptions()));
        Assert.False(policy.RequireDeviceBound);
        Assert.Equal(PasskeyPolicyDecision.Accepted, policy.Evaluate(isBackupEligible: true));
    }

    [Fact]
    public void ConfiguredOn_RefusesBackupEligibleOnly()
    {
        var policy = new PasskeyPolicy(new StaticMonitor(new PasskeyOptions { RequireDeviceBound = true }));
        Assert.True(policy.RequireDeviceBound);
        Assert.Equal(PasskeyPolicyDecision.DeviceBoundRequired, policy.Evaluate(isBackupEligible: true));
        Assert.Equal(PasskeyPolicyDecision.Accepted, policy.Evaluate(isBackupEligible: false));
    }

    [Fact]
    public void BoundFromTheEnvironmentForm()
    {
        var options = TestOptions.Configuration([("Passkeys:RequireDeviceBound", "true")]).Bind<PasskeyOptions>(PasskeyOptions.SectionName);
        Assert.True(options.RequireDeviceBound);
    }

    private sealed class StaticMonitor(PasskeyOptions value) : IOptionsMonitor<PasskeyOptions>
    {
        public PasskeyOptions CurrentValue => value;
        public PasskeyOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<PasskeyOptions, string?> listener) => null;
    }
}

public class DeviceBoundModeFactory : CustomWebApplicationFactory
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseSetting("Passkeys:RequireDeviceBound", "true");
    }
}

/// <summary>Setting off (the default): a synced passkey registers exactly as before and the
/// WebAuthn options carry no hint.</summary>
public class PasskeyDeviceBoundOffTests(CustomWebApplicationFactory factory) : IClassFixture<CustomWebApplicationFactory>
{
    [Fact]
    public async Task BackupEligiblePasskey_IsStored_AndOptionsCarryNoHints()
    {
        var client = factory.CreateClient();
        using var key = new FakePasskey { BackupEligible = true };
        var token = await PasskeyHttp.RegisterAsync(factory, client, "Alex", key);
        Assert.NotEmpty(token);

        await factory.WithDbAsync(async db =>
            Assert.Equal(key.CredentialId, (await db.PasskeyCredentials.SingleAsync()).CredentialId));

        var (_, optionsJson) = await PasskeyHttp.BeginAsync(client, "/api/auth/register/begin-additional", sessionToken: token);
        Assert.DoesNotContain("security-key", optionsJson);
        Assert.DoesNotContain("cross-platform", optionsJson);
    }
}

/// <summary>Passkeys:RequireDeviceBound=true on every registration path that ends in register/complete.</summary>
public class PasskeyDeviceBoundOnTests(DeviceBoundModeFactory factory) : IClassFixture<DeviceBoundModeFactory>
{
    private static async Task AssertRefusedAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var dto = await response.Content.ReadFromJsonAsync<RegistrationGateErrorDto>();
        Assert.Equal("device_bound_required", dto?.Reason);
    }

    [Fact]
    public async Task FirstRegistration_BackupEligible_IsRefused_AndNothingIsStored()
    {
        var client = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var setupSecret = await scope.ServiceProvider.GetRequiredService<SystemSecretsService>().EnsureSetupSecretAsync();
        // The three scenarios share one database in any order, so count relative to the start.
        var usersBefore = await factory.WithDbAsync(db => db.AuthUsers.CountAsync());
        var credentialsBefore = await factory.WithDbAsync(db => db.PasskeyCredentials.CountAsync());
        var sessionsBefore = await factory.WithDbAsync(db => db.AuthSessions.CountAsync());

        using var synced = new FakePasskey { BackupEligible = true };
        var (optionsId, optionsJson) = await PasskeyHttp.BeginAsync(client, "/api/auth/register/begin",
            new PasskeyRegisterBeginRequestDto { DisplayName = "Alex", SetupSecret = setupSecret });
        var refused = await PasskeyHttp.CompleteAsync(client, "/api/auth/register/complete", optionsId,
            synced.CreateAttestationResponse(optionsJson, PasskeyHttp.Origin));
        await AssertRefusedAsync(refused);

        Assert.Equal(credentialsBefore, await factory.WithDbAsync(db => db.PasskeyCredentials.CountAsync()));
        Assert.Equal(usersBefore, await factory.WithDbAsync(db => db.AuthUsers.CountAsync()));
        Assert.Equal(sessionsBefore, await factory.WithDbAsync(db => db.AuthSessions.CountAsync()));
    }

    [Fact]
    public async Task DeviceBoundPasskey_IsStored_AndOptionsSteerToSecurityKeys()
    {
        var client = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var setupSecret = await scope.ServiceProvider.GetRequiredService<SystemSecretsService>().EnsureSetupSecretAsync();

        using var bound = new FakePasskey();
        var (optionsId, optionsJson) = await PasskeyHttp.BeginAsync(client, "/api/auth/register/begin",
            new PasskeyRegisterBeginRequestDto { DisplayName = "Bea", SetupSecret = setupSecret });
        Assert.Contains("security-key", optionsJson);
        var ok = await PasskeyHttp.CompleteAsync(client, "/api/auth/register/complete", optionsId,
            bound.CreateAttestationResponse(optionsJson, PasskeyHttp.Origin));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);

        Assert.True(await factory.WithDbAsync(db => db.PasskeyCredentials.AnyAsync(c => c.CredentialId == bound.CredentialId)));
    }

    [Fact]
    public async Task AdditionalPasskey_BackupEligible_IsRefused_AndOnlyTheDeviceBoundOneIsKept()
    {
        var client = factory.CreateClient();
        using var first = new FakePasskey();
        var token = await PasskeyHttp.RegisterAsync(factory, client, "Cem", first);
        var before = await factory.WithDbAsync(db => db.PasskeyCredentials.CountAsync());

        using var synced = new FakePasskey { BackupEligible = true };
        var (optionsId, optionsJson) = await PasskeyHttp.BeginAsync(client, "/api/auth/register/begin-additional", sessionToken: token);
        var refused = await PasskeyHttp.CompleteAsync(client, "/api/auth/register/complete", optionsId,
            synced.CreateAttestationResponse(optionsJson, PasskeyHttp.Origin), token);
        await AssertRefusedAsync(refused);
        Assert.Equal(before, await factory.WithDbAsync(db => db.PasskeyCredentials.CountAsync()));
        Assert.False(await factory.WithDbAsync(db => db.PasskeyCredentials.AnyAsync(c => c.CredentialId == synced.CredentialId)));

        using var second = new FakePasskey();
        var (optionsId2, optionsJson2) = await PasskeyHttp.BeginAsync(client, "/api/auth/register/begin-additional", sessionToken: token);
        var ok = await PasskeyHttp.CompleteAsync(client, "/api/auth/register/complete", optionsId2,
            second.CreateAttestationResponse(optionsJson2, PasskeyHttp.Origin), token);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(before + 1, await factory.WithDbAsync(db => db.PasskeyCredentials.CountAsync()));
    }
}
