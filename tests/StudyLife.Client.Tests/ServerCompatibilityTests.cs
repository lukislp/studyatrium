// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using Bunit;
using Microsoft.Extensions.DependencyInjection;
using StudyLife.Client.Models;
using StudyLife.Client.Pages;
using StudyLife.Client.Services;
using StudyLife.Client.Shared;
using StudyLife.Shared;

namespace StudyLife.Client.Tests;

/// <summary>The rule for which servers this client works with: older than 5.0.0 is refused, anything
/// unreadable is let through.</summary>
public class ServerCompatibilityTests
{
    [Theory]
    [InlineData("4.23.2", false)]
    [InlineData("4.99.0+abc123", false)]
    [InlineData("v4.0.0", false)]
    [InlineData("0.9.0", false)]
    [InlineData("5.0.0", true)]
    [InlineData("5.1.0-rc.1", true)]
    [InlineData("5.0.0+build.7", true)]
    [InlineData("6.0.0", true)]
    [InlineData("10.2.3", true)]
    [InlineData("", true)]
    [InlineData("   ", true)]
    [InlineData(null, true)]
    [InlineData("garbage", true)]
    [InlineData("dev", true)]
    [InlineData("1.0.0", true)]
    [InlineData("1.0.0+abc", true)]
    [InlineData("1.0.1", false)]
    [InlineData("4abc", true)]
    [InlineData("99999999999.0.0", true)]
    public void IsSupported_follows_the_major_version(string? version, bool expected) =>
        Assert.Equal(expected, ServerCompatibility.IsSupported(version));

    [Fact]
    public void The_minimum_version_text_matches_the_minimum_major() =>
        Assert.Equal(ServerCompatibility.MinimumMajor, int.Parse(ServerCompatibility.MinimumVersion.Split('.')[0]));
}

public class ServerCompatibilityStateTests
{
    private static ServerCompatibilityState StateFor(ScriptedServer server) =>
        new(new HttpClient(server) { BaseAddress = new Uri("https://studylife.test/") });

    [Fact]
    public async Task An_old_server_is_reported_with_its_version()
    {
        var server = new ScriptedServer().OnJson("GET api/instance", new InstanceInfoDto { Id = "x", Version = "4.23.2" });

        var status = await StateFor(server).GetAsync();

        Assert.False(status.IsSupported);
        Assert.Equal("4.23.2", status.Version);
    }

    [Fact]
    public async Task A_current_server_is_supported_and_asked_only_once()
    {
        var server = new ScriptedServer().OnJson("GET api/instance", new InstanceInfoDto { Id = "x", Version = "5.0.0" });
        var state = StateFor(server);

        Assert.True((await state.GetAsync()).IsSupported);
        Assert.True((await state.GetAsync()).IsSupported);

        Assert.Equal(1, server.Count("GET api/instance"));
    }

    [Fact]
    public async Task Without_an_answer_the_server_counts_as_compatible_and_is_asked_again()
    {
        var server = new ScriptedServer(); // api/instance -> 404
        var state = StateFor(server);

        Assert.True((await state.GetAsync()).IsSupported);
        Assert.True((await state.GetAsync()).IsSupported);

        Assert.Equal(2, server.Count("GET api/instance"));
    }

    [Fact]
    public async Task An_unreadable_version_counts_as_compatible()
    {
        var server = new ScriptedServer().OnJson("GET api/instance", new InstanceInfoDto { Id = "x", Version = "dev" });

        Assert.True((await StateFor(server).GetAsync()).IsSupported);
    }
}

/// <summary>The notice itself and the setup page behind an old server. Texts render as their keys here.</summary>
public class ServerOutdatedNoticeTests : PageBunitTest
{
    private ScriptedServer ServerWithVersion(string version) =>
        Arrange(s => s
            .OnJson("GET api/instance", new InstanceInfoDto { Id = "x", Version = version })
            .OnJson("GET api/studyprograms", Array.Empty<StudyProgramSummaryDto>()));

    [Fact]
    public void An_old_server_gets_a_non_dismissable_alert()
    {
        ServerWithVersion("4.23.2");
        var cut = Render<ServerOutdatedNotice>();

        var notice = cut.WaitForElement(".server-outdated-notice", ChainTimeout);

        Assert.Equal("alert", notice.GetAttribute("role"));
        Assert.Empty(cut.FindAll("button"));
    }

    [Fact]
    public void A_current_server_shows_nothing()
    {
        var server = ServerWithVersion("5.1.0-rc.1");
        var cut = Render<ServerOutdatedNotice>();

        cut.WaitForAssertion(() => Assert.Equal(1, server.Count("GET api/instance")), ChainTimeout);
        Assert.Empty(cut.FindAll(".server-outdated-notice"));
    }

    [Fact]
    public void Setup_on_an_old_server_leaves_out_the_programme_section()
    {
        ServerWithVersion("4.23.2");
        var cut = Render<Setup>();

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".setup-section")), ChainTimeout);

        Assert.Empty(cut.FindAll(".btn-template-programme"));
        Assert.Empty(cut.FindAll(".btn-add-programme"));
        Assert.Empty(cut.FindAll(".programme-select"));
    }

    [Fact]
    public void Setup_on_a_current_server_keeps_the_programme_section()
    {
        ServerWithVersion("5.0.0");
        var cut = Render<Setup>();

        cut.WaitForElement(".btn-template-programme", ChainTimeout);
    }
}
