// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Diagnostics;
using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using StudyLife.Server.Data;
using StudyLife.Server.Services;
using StudyLife.Server.Services.Outbound;
using StudyLife.Server.Services.Push;

namespace StudyLife.Server.Tests;

/// <summary>The direct Apple way as a fake port that records every alert.</summary>
internal sealed class RecordingApplePush(DeliveryOutcome outcome = DeliveryOutcome.Delivered, bool available = true) : IAppleDevicePush
{
    public List<(string Token, PushAlert Alert)> Alerts { get; } = [];
    public bool IsAvailable => available;

    public Task<DeliveryOutcome> SendAlertAsync(AppleDeviceTarget target, PushAlert alert)
    {
        lock (Alerts) Alerts.Add((target.Token, alert));
        return Task.FromResult(outcome);
    }

    public Task<DeliveryOutcome> UpdateLiveActivityAsync(LiveActivityTarget target, LiveActivityState state,
        DateTimeOffset staleAt, PushAlert? alert = null) => throw new NotSupportedException();

    public Task<DeliveryOutcome> EndLiveActivityAsync(LiveActivityTarget target, LiveActivityState state)
        => throw new NotSupportedException();
}

/// <summary>The relay way as a fake port: records every alert and answers what the test says.</summary>
internal sealed class RecordingRelayPush(DeliveryOutcome outcome = DeliveryOutcome.Delivered, bool available = true) : IRelayDevicePush
{
    public List<(RelayDeviceTarget Target, PushAlert Alert)> Alerts { get; } = [];
    public bool IsAvailable => available;

    /// <summary>Runs while the alert is "at the relay", before the answer comes back.</summary>
    public Func<RelayDeviceTarget, CancellationToken, Task>? WhileSending { get; set; }

    public async Task<DeliveryOutcome> SendAlertAsync(RelayDeviceTarget target, PushAlert alert, CancellationToken cancellationToken)
    {
        lock (Alerts) Alerts.Add((target, alert));
        if (WhileSending is { } hook)
        {
            try
            {
                await hook(target, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return DeliveryOutcome.Failed; // what the real adapter reports for a used-up budget
            }
        }
        return outcome;
    }
}

internal static class FanOutRows
{
    public const string Payload = "{\"title\":\"Hello\",\"body\":\"World\"}";

    public static PushSubscriptionEntity Apns(string token, int? sessionId, int id = 0) => new()
    {
        Id = id,
        AuthUserId = 1,
        Channel = PushSubscriptionEntity.ChannelApns,
        ApnsToken = token,
        Endpoint = "apns:" + token,
        AuthSessionId = sessionId,
        CreatedAt = DateTime.UtcNow,
    };

    public static PushSubscriptionEntity Web(int? sessionId = null, int id = 0) => new()
    {
        Id = id,
        AuthUserId = 1,
        Endpoint = "https://push.example.test/abc",
        P256dh = "p",
        Auth = "a",
        AuthSessionId = sessionId,
    };

    public static RelayRegistrationEntity Relay(int sessionId, int id = 0)
    {
        var row = RelayTestValues.NewRow(1, sessionId, DateTime.UtcNow.AddDays(20));
        row.Id = id;
        return row;
    }

    public static WebPushDelivery KeylessWebPush() => new(new VapidKeysHolder(), new UserSuppliedUrlHttpClient());
}

/// <summary>
/// The coexistence rule, on the one place that holds it: a device with a usable relay
/// registration gets an alert through the relay and NOT also through its direct apns row; the
/// join is the sign-in session. Fake ports, no database.
/// </summary>
public class PushDispatcherCoexistenceTests
{
    private static async Task<UserAlertDispatch> SendAsync(RecordingApplePush apple, RecordingRelayPush relay,
        PushSubscriptionEntity[] subscriptions, RelayRegistrationEntity[] registrations)
    {
        using var web = FanOutRows.KeylessWebPush();
        return await new PushDispatcher(apple, relay)
            .SendToUserAsync(subscriptions, registrations, FanOutRows.Payload, web, CancellationToken.None);
    }

    [Fact]
    public async Task RelayOnly_OneSendThroughTheRelay_WithTheRowsValuesAndTheAlert()
    {
        var apple = new RecordingApplePush();
        var relay = new RecordingRelayPush();
        var registration = FanOutRows.Relay(sessionId: 7);

        var dispatch = await SendAsync(apple, relay, [], [registration]);

        var sent = Assert.Single(relay.Alerts);
        Assert.Equal(registration.Ticket, sent.Target.Ticket);
        Assert.Equal(registration.ContentKey, sent.Target.ContentKey.ToArray());
        Assert.Equal(registration.ContentKeyId, sent.Target.ContentKeyId);
        Assert.Equal(new PushAlert("Hello", "World"), sent.Alert);
        Assert.Empty(apple.Alerts);
        Assert.Empty(dispatch.Subscriptions);
        Assert.Equal(DeliveryOutcome.Delivered, Assert.Single(dispatch.RelayRegistrations).Outcome);
    }

    [Fact]
    public async Task DirectOnly_GoesToAppleAsBefore()
    {
        var apple = new RecordingApplePush();
        var relay = new RecordingRelayPush();

        var dispatch = await SendAsync(apple, relay, [FanOutRows.Apns("token-a", sessionId: 7)], []);

        Assert.Equal("token-a", Assert.Single(apple.Alerts).Token);
        Assert.Empty(relay.Alerts);
        Assert.Equal(DeliveryOutcome.Delivered, Assert.Single(dispatch.Subscriptions).Result.Outcome);
    }

    [Fact]
    public async Task BothRowsForOneSession_ExactlyOneSend_ThroughTheRelay_AndTheDirectRowIsKept()
    {
        // TargetGone would delete a row that was pushed directly: it must not even be asked.
        var apple = new RecordingApplePush(DeliveryOutcome.TargetGone);
        var relay = new RecordingRelayPush();
        var direct = FanOutRows.Apns("token-a", sessionId: 7);

        var dispatch = await SendAsync(apple, relay, [direct], [FanOutRows.Relay(sessionId: 7)]);

        Assert.Single(relay.Alerts);
        Assert.Empty(apple.Alerts);
        var row = Assert.Single(dispatch.Subscriptions);
        Assert.Same(direct, row.Subscription);
        Assert.False(row.Result.RemoveSubscription);
        Assert.False(row.Result.ViaWebPush);
    }

    [Fact]
    public async Task TwoDevicesOfOneUser_OnDifferentWays_EachGetsTheAlertOnce()
    {
        var apple = new RecordingApplePush();
        var relay = new RecordingRelayPush();
        var phoneRegistration = FanOutRows.Relay(sessionId: 7);

        await SendAsync(apple, relay,
            [FanOutRows.Apns("phone-token", sessionId: 7), FanOutRows.Apns("pad-token", sessionId: 8)],
            [phoneRegistration]);

        Assert.Equal(phoneRegistration.Ticket, Assert.Single(relay.Alerts).Target.Ticket); // the phone, through the relay
        Assert.Equal("pad-token", Assert.Single(apple.Alerts).Token);                       // the iPad, directly
    }

    /// <summary>A direct row without a session (registered before the column existed, or by an
    /// API key) cannot be joined to a device, so it is served as before - losing a notification
    /// would be worse than a doubled one for the one install this can concern.</summary>
    [Fact]
    public async Task ADirectRowWithoutASession_IsStillPushedDirectly()
    {
        var apple = new RecordingApplePush();
        var relay = new RecordingRelayPush();

        await SendAsync(apple, relay, [FanOutRows.Apns("legacy-token", sessionId: null)], [FanOutRows.Relay(sessionId: 7)]);

        Assert.Single(relay.Alerts);
        Assert.Equal("legacy-token", Assert.Single(apple.Alerts).Token);
    }

    [Fact]
    public async Task WebPushRows_AreUntouched_EvenForASessionWithARelayRegistration()
    {
        var apple = new RecordingApplePush();
        var relay = new RecordingRelayPush();

        var dispatch = await SendAsync(apple, relay, [FanOutRows.Web(sessionId: 7)], [FanOutRows.Relay(sessionId: 7)]);

        Assert.True(Assert.Single(dispatch.Subscriptions).Result.ViaWebPush);
        Assert.Single(relay.Alerts);
    }

    [Fact]
    public async Task WithTheIntegrationOff_RegistrationsAreIgnored_AndEveryRowGoesItsOldWay()
    {
        var apple = new RecordingApplePush();
        var relay = new RecordingRelayPush(available: false);

        var dispatch = await SendAsync(apple, relay, [FanOutRows.Apns("token-a", sessionId: 7)], [FanOutRows.Relay(sessionId: 7)]);

        Assert.Empty(relay.Alerts);
        Assert.Equal("token-a", Assert.Single(apple.Alerts).Token);
        Assert.Empty(dispatch.RelayRegistrations);
    }

    [Theory]
    [InlineData(DeliveryOutcome.TargetGone)]
    [InlineData(DeliveryOutcome.TargetExpired)]
    [InlineData(DeliveryOutcome.Failed)]
    public async Task ARelayAnswer_IsReportedForItsRegistration_AndNeverLeadsToADirectSendOfTheSameAlert(DeliveryOutcome outcome)
    {
        var apple = new RecordingApplePush();
        var relay = new RecordingRelayPush(outcome);
        var registration = FanOutRows.Relay(sessionId: 7);

        var dispatch = await SendAsync(apple, relay, [FanOutRows.Apns("token-a", sessionId: 7)], [registration]);

        var reported = Assert.Single(dispatch.RelayRegistrations);
        Assert.Same(registration, reported.Registration);
        Assert.Equal(outcome, reported.Outcome);
        Assert.Single(relay.Alerts);
        Assert.Empty(apple.Alerts);
    }
}

/// <summary>
/// The fan-out as the callers use it, against the real tables: what the relay's answers do to
/// the stored registration, and which way the NEXT alert takes afterwards.
/// </summary>
public class UserAlertFanOutTests : IClassFixture<CustomWebApplicationFactory>, IAsyncLifetime
{
    private readonly CustomWebApplicationFactory _factory;

    public UserAlertFanOutTests(CustomWebApplicationFactory factory) => _factory = factory;

    public Task InitializeAsync() => _factory.WithDbAsync(async db =>
    {
        await db.RelayRegistrations.IgnoreQueryFilters().ExecuteDeleteAsync();
        await db.PushSubscriptions.IgnoreQueryFilters().ExecuteDeleteAsync();
        await db.SentReminders.IgnoreQueryFilters().ExecuteDeleteAsync();
    });

    public Task DisposeAsync() => Task.CompletedTask;

    /// <summary>A signed-in device: a session, optionally its direct apns row and its relay registration.</summary>
    private async Task<(int SessionId, RelayRegistrationEntity? Registration)> NewDeviceAsync(
        string? apnsToken, bool relay, DateTime? ticketExpiresAt = null)
    {
        var token = await SessionTestHelpers.IssueSessionAsync(_factory);
        return await _factory.WithDbAsync(async db =>
        {
            var hash = AuthSessionService.HashToken(token);
            var sessionId = await db.AuthSessions.Where(s => s.TokenHash == hash).Select(s => s.Id).SingleAsync();
            if (apnsToken is not null) db.PushSubscriptions.Add(FanOutRows.Apns(apnsToken, sessionId));
            RelayRegistrationEntity? registration = null;
            if (relay)
                db.RelayRegistrations.Add(registration = RelayTestValues.NewRow(1, sessionId, ticketExpiresAt ?? DateTime.UtcNow.AddDays(20)));
            await db.SaveChangesAsync();
            return (sessionId, registration);
        });
    }

    /// <summary>One alert for user 1 in a scope of its own (a worker tick or a web request).</summary>
    private async Task<IReadOnlyList<SubscriptionDelivery>> SendAlertAsync(IAppleDevicePush apple, IRelayDevicePush relay, int alerts = 1)
    {
        using var user = CurrentUserAccessor.BeginBackgroundScope(1);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<StudyLifeDb>();
        var fanOut = new UserAlertFanOut(new PushDispatcher(apple, relay), scope.ServiceProvider.GetRequiredService<IRelayRegistrationService>());
        using var web = FanOutRows.KeylessWebPush();
        IReadOnlyList<SubscriptionDelivery> last = [];
        for (var i = 0; i < alerts; i++)
            last = await fanOut.SendAsync(await db.PushSubscriptions.ToListAsync(), FanOutRows.Payload, web, CancellationToken.None);
        return last;
    }

    private Task<List<RelayRegistrationEntity>> RegistrationsAsync() =>
        _factory.WithDbAsync(db => db.RelayRegistrations.IgnoreQueryFilters().AsNoTracking().ToListAsync());

    [Fact]
    public async Task RelayOnlyDevice_IsARecipient_AndGetsTheAlertThroughTheRelay()
    {
        var (_, registration) = await NewDeviceAsync(apnsToken: null, relay: true);
        var apple = new RecordingApplePush();
        var relay = new RecordingRelayPush();

        using (CurrentUserAccessor.BeginBackgroundScope(1))
        using (var scope = _factory.Services.CreateScope())
        {
            var fanOut = new UserAlertFanOut(new PushDispatcher(apple, relay), scope.ServiceProvider.GetRequiredService<IRelayRegistrationService>());
            Assert.True(await fanOut.HasRelayDevicesAsync());
        }
        await SendAlertAsync(apple, relay);

        Assert.Equal(registration!.Ticket, Assert.Single(relay.Alerts).Target.Ticket);
        Assert.Empty(apple.Alerts);
        Assert.Single(await RegistrationsAsync());
    }

    [Fact]
    public async Task ADeviceWithBothRows_GetsEveryAlertOnce_ThroughTheRelay()
    {
        await NewDeviceAsync("token-a", relay: true);
        var apple = new RecordingApplePush();
        var relay = new RecordingRelayPush();

        await SendAlertAsync(apple, relay, alerts: 3);

        Assert.Equal(3, relay.Alerts.Count);
        Assert.Empty(apple.Alerts);
    }

    [Fact]
    public async Task ARegistrationTheRelayCallsGone_IsDeleted_AndTheNextAlertTakesTheDirectRow()
    {
        await NewDeviceAsync("token-a", relay: true);
        var apple = new RecordingApplePush();
        var relay = new RecordingRelayPush(DeliveryOutcome.TargetGone);

        await SendAlertAsync(apple, relay, alerts: 2);

        Assert.Empty(await RegistrationsAsync());
        Assert.Single(relay.Alerts);                                  // the first alert, once
        Assert.Equal("token-a", Assert.Single(apple.Alerts).Token);   // the second alert, directly
    }

    /// <summary>ticket_expired although the stored expiry said "valid": the row stays (the app
    /// renews it), but nothing more is sent to it - in this fan-out and in every later one -
    /// until a renewal replaces ticket and expiry. Until then the device has its direct row.</summary>
    [Fact]
    public async Task ATicketTheRelayCallsExpired_KeepsTheRow_StopsTheRelaySends_AndFallsBackToTheDirectRow()
    {
        var (_, registration) = await NewDeviceAsync("token-a", relay: true);
        var apple = new RecordingApplePush();
        var relay = new RecordingRelayPush(DeliveryOutcome.TargetExpired);

        await SendAlertAsync(apple, relay, alerts: 2); // same scope: the memoized list must forget it
        await SendAlertAsync(apple, relay);            // a later tick or request: the stored expiry says so

        var row = Assert.Single(await RegistrationsAsync());
        Assert.Equal(registration!.Ticket, row.Ticket);
        Assert.True(row.TicketExpiresAt <= DateTime.UtcNow);
        Assert.Equal(registration.UpdatedAt, row.UpdatedAt);
        Assert.Single(relay.Alerts);
        Assert.Equal(2, apple.Alerts.Count);
    }

    [Fact]
    public async Task ARegistrationWhoseStoredTicketHasExpired_IsNotSentToAtAll_TheDirectRowServesTheDevice()
    {
        await NewDeviceAsync("token-a", relay: true, ticketExpiresAt: DateTime.UtcNow.AddMinutes(-1));
        var apple = new RecordingApplePush();
        var relay = new RecordingRelayPush();

        await SendAlertAsync(apple, relay);

        Assert.Empty(relay.Alerts);
        Assert.Equal("token-a", Assert.Single(apple.Alerts).Token);
        Assert.Single(await RegistrationsAsync()); // kept for the renewal
    }

    [Theory]
    [InlineData(DeliveryOutcome.Delivered)]
    [InlineData(DeliveryOutcome.Failed)]
    public async Task EveryOtherAnswer_KeepsTheRegistrationAsItIs(DeliveryOutcome outcome)
    {
        var (_, registration) = await NewDeviceAsync("token-a", relay: true);
        var relay = new RecordingRelayPush(outcome);

        await SendAlertAsync(new RecordingApplePush(), relay, alerts: 2);

        var row = Assert.Single(await RegistrationsAsync());
        Assert.Equal(registration!.TicketExpiresAt, row.TicketExpiresAt);
        Assert.Equal(2, relay.Alerts.Count); // one per alert: a failed alert is not repeated, the next one is sent
    }

    /// <summary>The device handed over a new registration while the old ticket's alert was at the
    /// relay: the verdict is about the old ticket and must not cost the device its new one.</summary>
    [Theory]
    [InlineData(DeliveryOutcome.TargetGone)]
    [InlineData(DeliveryOutcome.TargetExpired)]
    public async Task AVerdictAboutAReplacedTicket_LeavesTheNewRegistrationAlone(DeliveryOutcome outcome)
    {
        var (sessionId, _) = await NewDeviceAsync(apnsToken: null, relay: true);
        var renewedTicket = RelayTestValues.NewTicket();
        var renewedExpiry = DateTime.UtcNow.AddDays(29);
        var relay = new RecordingRelayPush(outcome)
        {
            WhileSending = (_, _) => _factory.WithDbAsync(db => db.RelayRegistrations.IgnoreQueryFilters()
                .Where(r => r.AuthSessionId == sessionId)
                .ExecuteUpdateAsync(set => set.SetProperty(r => r.Ticket, renewedTicket).SetProperty(r => r.TicketExpiresAt, renewedExpiry))),
        };

        await SendAlertAsync(new RecordingApplePush(), relay);

        var row = Assert.Single(await RegistrationsAsync());
        Assert.Equal(renewedTicket, row.Ticket);
        Assert.Equal(renewedExpiry, row.TicketExpiresAt);
    }

    [Fact]
    public async Task WithTheIntegrationOff_NoRegistrationIsRead_AndTheDirectRowIsPushedAsBefore()
    {
        await NewDeviceAsync("token-a", relay: true);
        var apple = new RecordingApplePush();
        var relay = new RecordingRelayPush(available: false);

        using (CurrentUserAccessor.BeginBackgroundScope(1))
        using (var scope = _factory.Services.CreateScope())
        {
            var fanOut = new UserAlertFanOut(new PushDispatcher(apple, relay), scope.ServiceProvider.GetRequiredService<IRelayRegistrationService>());
            Assert.False(await fanOut.HasRelayDevicesAsync());
        }
        await SendAlertAsync(apple, relay);

        Assert.Empty(relay.Alerts);
        Assert.Equal("token-a", Assert.Single(apple.Alerts).Token);
    }

    // ── The worker ────────────────────────────────────────────────────────────────────────

    private BackgroundTaskService Worker(IRelayDevicePush relay, IAppleDevicePush? apple = null, TimeSpan? budget = null)
    {
        apple ??= new RecordingApplePush();
        return new BackgroundTaskService(
            _factory.Services,
            _factory.Services.GetRequiredService<VapidKeysHolder>(),
            _factory.Services.GetRequiredService<ILogger<BackgroundTaskService>>(),
            apple,
            webPush: _factory.Services.GetRequiredService<WebPushDelivery>(),
            pushDispatcher: new PushDispatcher(apple, relay))
        {
            PerUserPushBudget = budget ?? BackgroundTaskService.DefaultPerUserPushBudget,
        };
    }

    private static async Task RunTickAsync(BackgroundTaskService service, params WorkerSubtask[] table)
    {
        var now = DateTime.UtcNow;
        foreach (var subtask in table) subtask.OpenTick(now);
        await service.RunPerUserSubtasksAsync(table, authUserId: 1, now);
    }

    /// <summary>A real reminder subtask for a user whose only device is registered with the
    /// relay: no PushSubscriptions row at all. The reminder goes out once, and the SentReminders
    /// key keeps the next run from sending it again - the dedup does not know about the relay.</summary>
    [Fact]
    public async Task TheWorker_SendsAReminderToARelayOnlyUser_Once()
    {
        await NewDeviceAsync(apnsToken: null, relay: true);
        var relay = new RecordingRelayPush();
        var service = Worker(relay);
        WorkerSubtask Inactivity() => new()
        {
            Name = "InactivityReminder",
            Scope = WorkerSubtaskScope.PerUser,
            ErrorMessage = "inactivity failed",
            RunForUser = service.RunInactivityReminderCheckAsync,
        };

        await RunTickAsync(service, Inactivity());
        await RunTickAsync(service, Inactivity());

        var sent = Assert.Single(relay.Alerts);
        Assert.False(string.IsNullOrEmpty(sent.Alert.Title));
        Assert.Equal(1, await _factory.WithDbAsync(db =>
            db.SentReminders.IgnoreQueryFilters().CountAsync(r => r.Key.StartsWith("inactivity:"))));
    }

    [Fact]
    public async Task TheWorker_WithoutAnyRecipient_StillSendsNothingAndClaimsNothing()
    {
        var relay = new RecordingRelayPush();
        var service = Worker(relay);

        await RunTickAsync(service, new WorkerSubtask
        {
            Name = "InactivityReminder",
            Scope = WorkerSubtaskScope.PerUser,
            ErrorMessage = "inactivity failed",
            RunForUser = service.RunInactivityReminderCheckAsync,
        });

        Assert.Empty(relay.Alerts);
        Assert.Equal(0, await _factory.WithDbAsync(db => db.SentReminders.IgnoreQueryFilters().CountAsync()));
    }

    /// <summary>A relay that never answers costs one user at most the per-user budget; the
    /// registration is kept, nothing is repeated, and the rest of the tick goes on.</summary>
    [Fact]
    public async Task TheWorkersPerUserBudget_CutsOffARelayThatNeverAnswers()
    {
        await NewDeviceAsync("token-a", relay: true);
        var relay = new RecordingRelayPush { WhileSending = (_, token) => Task.Delay(Timeout.InfiniteTimeSpan, token) };
        var service = Worker(relay, budget: TimeSpan.FromMilliseconds(400));
        var results = new List<BackgroundTaskService.PushSendResult>();
        var laterSubtaskRan = false;

        var watch = Stopwatch.StartNew();
        await RunTickAsync(service,
            new WorkerSubtask
            {
                Name = "slow relay",
                Scope = WorkerSubtaskScope.PerUser,
                ErrorMessage = "slow relay failed",
                RunForUser = async (_, getSubscriptions) =>
                {
                    for (var i = 0; i < 3; i++)
                        results.AddRange(await service.SendAlertAsync(service.GetPushClient(), await getSubscriptions(), FanOutRows.Payload, "push failed for subscription {SubscriptionId}"));
                },
            },
            new WorkerSubtask
            {
                Name = "later",
                Scope = WorkerSubtaskScope.PerUser,
                ErrorMessage = "later failed",
                RunForUser = (_, _) => { laterSubtaskRan = true; return Task.CompletedTask; },
            });

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"took {watch.Elapsed}");
        Assert.Single(relay.Alerts);                        // the alert that hung; the other two were skipped
        Assert.Equal(3, results.Count);                     // the direct row of the same device, three times ...
        Assert.All(results, r => Assert.False(r.Expired));  // ... never pushed, never deleted
        Assert.Single(await RegistrationsAsync());
        Assert.True(laterSubtaskRan);
    }
}

/// <summary>
/// The new-record push runs inside the request that saved the session. With the real adapter and
/// a relay that never answers, the request still succeeds, within the adapter's send timeout, and
/// the record counts as announced (no second attempt later).
/// </summary>
public class NewRecordPushThroughTheRelayTests : IClassFixture<NewRecordPushThroughTheRelayTests.HangingRelayFactory>
{
    private static readonly TimeSpan ShortSendTimeout = TimeSpan.FromMilliseconds(400);
    private readonly HangingRelayFactory _factory;

    public NewRecordPushThroughTheRelayTests(HangingRelayFactory factory) => _factory = factory;

    public sealed class HangingRelayFactory : CustomWebApplicationFactory
    {
        internal RelayPushHarness Harness { get; } = new(ShortSendTimeout);

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IRelayDevicePush>();
                services.AddSingleton<IRelayDevicePush>(Harness.Push);
            });
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) Harness.Dispose();
        }
    }

    [Fact]
    public async Task ARelayThatNeverAnswers_DoesNotFailOrStallTheRequest_AndTheAlertIsNotRepeated()
    {
        var token = await SessionTestHelpers.IssueSessionAsync(_factory);
        var client = SessionTestHelpers.ClientWithSession(_factory, token);
        await NewRecordPushDelivery.EnableNewRecordAsync(client);
        await _factory.WithDbAsync(async db =>
        {
            var hash = AuthSessionService.HashToken(token);
            var sessionId = await db.AuthSessions.Where(s => s.TokenHash == hash).Select(s => s.Id).SingleAsync();
            // The device's only registration: no PushSubscriptions row at all.
            db.RelayRegistrations.Add(new RelayRegistrationEntity
            {
                AuthUserId = 1,
                AuthSessionId = sessionId,
                Ticket = _factory.Harness.Ticket,
                TicketExpiresAt = DateTime.UtcNow.AddDays(20),
                ContentKey = _factory.Harness.Key,
                ContentKeyId = RelayPushHarness.KeyId,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        });
        await NewRecordPushDelivery.CreateCompletedAsync(client, DateTime.Now.AddDays(-3), TimeSpan.FromHours(1));
        _factory.Harness.Transport.Hang();

        var watch = Stopwatch.StartNew();
        var record = await NewRecordPushDelivery.CreateCompletedAsync(client, DateTime.Now.AddDays(-1), TimeSpan.FromHours(5));

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"took {watch.Elapsed}");
        // The alert left the server once, encrypted for this device, and is not sent again.
        var envelope = Assert.Single(_factory.Harness.Transport.Sent);
        Assert.Equal("alert", RelayPushHarness.Body(envelope).GetProperty("type").GetString());
        Assert.Equal(1, await NewRecordPushDelivery.CountRecordRemindersAsync(_factory, record.Id));
        Assert.Single(await _factory.WithDbAsync(db => db.RelayRegistrations.IgnoreQueryFilters().AsNoTracking().ToListAsync()));
        // The next request is served as usual.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/sessions")).StatusCode);
    }
}
