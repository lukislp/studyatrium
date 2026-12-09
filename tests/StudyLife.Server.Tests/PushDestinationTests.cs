// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Text.Json;
using System.Text.RegularExpressions;
using PushRelay.Client;
using StudyLife.Server.Services.Push;

namespace StudyLife.Server.Tests;

/// <summary>
/// A tap on a push opens the page that fits the alert: the server sends a destination name per
/// alert type (never a URL), through the Web Push payload and through the end-to-end encrypted
/// relay content.
/// </summary>
public class PushDestinationTests
{
    private static string RepoFile(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "StudyLife.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine([dir!.FullName, .. parts]);
    }

    // ---- the names ----

    [Fact]
    public void TheNames_AreExactlyTheFourTheAppsAndWorkersMap_AndAllMeetTheRelayRule()
    {
        Assert.Equal(["calendar", "focus", "courses", "stats"], PushDestination.All);
        Assert.All(PushDestination.All, name => Assert.True(PushDestination.IsValid(name), name));
    }

    [Theory]
    [InlineData("calendar", true)]
    [InlineData("a", true)]
    [InlineData("mower-map", true)]
    [InlineData("a23456789012345678901234567890bc", true)]   // 32 characters
    [InlineData("a234567890123456789012345678901bc", false)]  // 33 characters
    [InlineData("", false)]
    [InlineData("1abc", false)]
    [InlineData("-abc", false)]
    [InlineData("Calendar", false)]
    [InlineData("cal_endar", false)]
    [InlineData("/calendar", false)]
    [InlineData("https://evil.example/", false)]
    [InlineData("calendar\n", false)]
    [InlineData(null, false)]
    public void IsValid_FollowsTheRelayRule(string? name, bool valid) => Assert.Equal(valid, PushDestination.IsValid(name));

    // ---- the payload ----

    [Fact]
    public void Payload_CarriesTheDestination_AndWithoutOneNoMember()
    {
        using var with = JsonDocument.Parse(PushPayload.Build("T", "B", PushDestination.Calendar));
        Assert.Equal("T", with.RootElement.GetProperty("title").GetString());
        Assert.Equal("B", with.RootElement.GetProperty("body").GetString());
        Assert.Equal("calendar", with.RootElement.GetProperty("dest").GetString());

        using var without = JsonDocument.Parse(PushPayload.Build("T", "B", null));
        Assert.False(without.RootElement.TryGetProperty("dest", out _));
        Assert.Equal(2, without.RootElement.EnumerateObject().Count());
    }

    [Fact]
    public void Payload_TextKeepsTheEscapingOfTheOldAnonymousPayload()
        => Assert.Equal(
            JsonSerializer.Serialize(new { title = "Übung \"1\"", body = "a<b>&" }),
            PushPayload.Build("Übung \"1\"", "a<b>&", null));

    [Theory]
    [InlineData("Calendar")]
    [InlineData("https://evil.example/")]
    [InlineData("")]
    public void Payload_RefusesAnInvalidDestination_ItIsABugOfTheCaller(string destination)
        => Assert.Throws<ArgumentException>(() => PushPayload.Build("T", "B", destination));

    [Theory]
    [InlineData("{\"title\":\"T\",\"body\":\"B\",\"dest\":\"stats\"}", "T", "B", "stats")]
    [InlineData("{\"title\":\"T\",\"body\":\"B\"}", "T", "B", null)]
    [InlineData("{\"title\":\"T\",\"body\":\"B\",\"dest\":null}", "T", "B", null)]
    // A destination that is not of the relay's syntax, or not even a string, is ignored: the alert is still sent.
    [InlineData("{\"title\":\"T\",\"body\":\"B\",\"dest\":\"https://evil.example/\"}", "T", "B", null)]
    [InlineData("{\"title\":\"T\",\"body\":\"B\",\"dest\":\"Calendar\"}", "T", "B", null)]
    [InlineData("{\"title\":\"T\",\"body\":\"B\",\"dest\":42}", "T", "B", null)]
    [InlineData("{\"title\":\"T\",\"body\":\"B\",\"dest\":{\"a\":1}}", "T", "B", null)]
    public void FromPayloadJson_ReadsTheDestination_AndIgnoresAnInvalidOne(string json, string title, string body, string? destination)
        => Assert.Equal(new PushAlert(title, body, destination), PushAlert.FromPayloadJson(json));

    [Theory]
    [InlineData("calendar")]
    [InlineData("focus")]
    [InlineData("courses")]
    [InlineData("stats")]
    public void BuiltPayload_RoundTripsThroughFromPayloadJson(string destination)
        => Assert.Equal(new PushAlert("Titel Ü", "Text", destination),
            PushAlert.FromPayloadJson(PushPayload.Build("Titel Ü", "Text", destination)));

    // ---- every alert type has its destination ----

    // The owner-approved mapping, per source file, in file order (opening a page never starts anything).
    public static TheoryData<string, string[]> AlertTypes() => new()
    {
        // session reminder, course goal deadline, inactivity, per-course inactivity
        { "BackgroundTaskService.Reminders.cs", ["Calendar", "Courses", "Focus", "Courses"] },
        // streak risk, weekly goal, course almost done, best study time
        { "BackgroundTaskService.Nudges.cs", ["Focus", "Stats", "Courses", "Focus"] },
        // comeback, monthly recap
        { "BackgroundTaskService.NotificationBatch2.cs", ["Focus", "Stats"] },
        // daily motivation
        { "BackgroundTaskService.Motivation.cs", ["Focus"] },
        // achievement, weekly recap
        { "BackgroundTaskService.Reports.cs", ["Stats", "Stats"] },
        // new personal record
        { "SessionService.cs", ["Stats"] },
    };

    [Theory]
    [MemberData(nameof(AlertTypes))]
    public void EveryAlertType_SendsItsDestination(string file, string[] expected)
    {
        var source = File.ReadAllText(RepoFile("src", "StudyLife.Server", "Services", file));

        var used = Regex.Matches(source, @"PushPayload\.Build\([^;]*,\s*PushDestination\.(\w+)\);")
            .Select(m => m.Groups[1].Value).ToArray();

        Assert.Equal(expected, used);
        Assert.DoesNotContain("JsonSerializer.Serialize(new { title", source);
    }

    [Fact]
    public void NoAlertIsBuiltOutsideThePayloadBuilder()
    {
        var services = RepoFile("src", "StudyLife.Server", "Services");
        var covered = AlertTypes().Select(row => (string)row[0]).ToHashSet();
        foreach (var file in Directory.EnumerateFiles(services, "*.cs", SearchOption.AllDirectories))
        {
            var name = Path.GetFileName(file);
            var text = File.ReadAllText(file);
            if (text.Contains("PushPayload.Build(") && name != "PushPayload.cs")
                Assert.True(covered.Contains(name), $"{name} builds an alert payload but is not in the mapping above");
            Assert.DoesNotContain("Serialize(new { title", text);
        }
    }

    // ---- the relay path ----

    [Theory]
    [InlineData("calendar")]
    [InlineData("stats")]
    [InlineData(null)]
    public async Task Relay_PassesTheDestinationInTheEncryptedContent(string? destination)
    {
        using var harness = new RelayPushHarness();

        var outcome = await harness.Push.SendAlertAsync(harness.Target, new PushAlert("T", "B", destination), CancellationToken.None);

        Assert.Equal(DeliveryOutcome.Delivered, outcome);
        var decrypted = harness.Decrypt(Assert.Single(harness.Transport.Sent));
        Assert.NotNull(decrypted);
        Assert.Equal(destination, decrypted!.Destination);
        Assert.Equal("T", decrypted.Title);
    }

    [Fact]
    public async Task Relay_AnInvalidDestinationInThePayloadIsDropped_TheAlertIsStillDelivered()
    {
        using var harness = new RelayPushHarness();
        var alert = PushAlert.FromPayloadJson("{\"title\":\"T\",\"body\":\"B\",\"dest\":\"https://evil.example/\"}");

        var outcome = await harness.Push.SendAlertAsync(harness.Target, alert, CancellationToken.None);

        Assert.Equal(DeliveryOutcome.Delivered, outcome);
        Assert.Null(harness.Decrypt(Assert.Single(harness.Transport.Sent))!.Destination);
    }

    // ---- the service workers ----

    private static string WorkerFile(string name) => File.ReadAllText(RepoFile("src", "StudyLife.Client", "wwwroot", name));

    // The routes of the client (Pages/*.razor): /calendar, /focus, /setup (courses), /auswertung (stats).
    private static readonly Dictionary<string, string> ExpectedRoutes = new()
    {
        [PushDestination.Calendar] = "/calendar",
        [PushDestination.Focus] = "/focus",
        [PushDestination.Courses] = "/setup",
        [PushDestination.Stats] = "/auswertung",
    };

    [Theory]
    [InlineData("service-worker.js")]
    [InlineData("service-worker.published.js")]
    public void BothWorkers_MapExactlyTheServersNamesToTheRoutes(string worker)
    {
        var js = WorkerFile(worker);

        var allowlist = Regex.Match(js, @"const NOTIFICATION_ROUTES = \{([^}]*)\};");
        Assert.True(allowlist.Success, "NOTIFICATION_ROUTES allowlist not found");
        var routes = Regex.Matches(allowlist.Groups[1].Value, @"(\w+):\s*'([^']*)'")
            .ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);

        Assert.Equal(ExpectedRoutes.OrderBy(p => p.Key), routes.OrderBy(p => p.Key));
        Assert.Equal(PushDestination.All.Order(), routes.Keys.Order());
    }

    [Theory]
    [InlineData("service-worker.js")]
    [InlineData("service-worker.published.js")]
    public void BothWorkers_NeverTakeAUrlFromThePayload(string worker)
    {
        var js = WorkerFile(worker);

        Assert.DoesNotContain("data.url", js);
        Assert.DoesNotContain("notification.data.url", js);
        Assert.Contains("data: typeof data.dest === 'string' ? { dest: data.dest } : {}", js);
    }
}
