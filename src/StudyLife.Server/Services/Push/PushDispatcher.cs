// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Server.Data;

namespace StudyLife.Server.Services.Push;

/// <summary>Result of sending one alert to one stored subscription row.</summary>
/// <param name="Outcome">What to do with the row: <see cref="DeliveryOutcome.TargetGone"/> means delete it.</param>
/// <param name="ViaWebPush">True when the row was served by Web Push (callers log only those failures).</param>
/// <param name="WebPushError">The exception of a failed Web Push delivery, if any.</param>
public readonly record struct PushDispatchResult(DeliveryOutcome Outcome, bool ViaWebPush = false, Exception? WebPushError = null)
{
    public bool RemoveSubscription => Outcome == DeliveryOutcome.TargetGone;
}

/// <summary>What became of one subscription row in a user's fan-out.</summary>
public readonly record struct SubscriptionDelivery(PushSubscriptionEntity Subscription, PushDispatchResult Result);

/// <summary>What became of one push relay registration in a user's fan-out:
/// <see cref="DeliveryOutcome.TargetGone"/> means delete it, <see cref="DeliveryOutcome.TargetExpired"/>
/// means send nothing more to it until the device has renewed it.</summary>
public readonly record struct RelayDelivery(RelayRegistrationEntity Registration, DeliveryOutcome Outcome);

/// <summary>One alert, fanned out over everything one user can be reached on.</summary>
public sealed record UserAlertDispatch(
    IReadOnlyList<SubscriptionDelivery> Subscriptions, IReadOnlyList<RelayDelivery> RelayRegistrations);

/// <summary>
/// The one place that decides how an alert reaches a user's devices. Browser rows go through
/// <see cref="WebPushDelivery"/>. A native device has two possible ways: the push relay
/// (<see cref="IRelayDevicePush"/>, a row of <c>RelayRegistrations</c>) and Apple directly
/// (<see cref="IAppleDevicePush"/>, an <c>apns</c> row of <c>PushSubscriptions</c>). Both tables
/// name the device by its sign-in session, and <see cref="SendToUserAsync"/> holds the rule that
/// keeps one device from being notified twice.
/// The payload is the Web Push payload JSON the worker builds ({"title":...,"body":...}); all
/// ways share its construction.
/// </summary>
public sealed class PushDispatcher(IAppleDevicePush apple, IRelayDevicePush? relay = null)
{
    /// <summary>True while the push relay integration is on. With it off no relay registration is
    /// ever looked at and every alert goes exactly the way it went before the relay existed.</summary>
    public bool SendsThroughRelay => relay is { IsAvailable: true };

    /// <summary>Sends the payload to one row, on that row's own channel. Native-app rows are a
    /// silent no-op (row kept) without a configured channel or a token; Web Push honours
    /// <paramref name="cancellationToken"/>.</summary>
    public async Task<PushDispatchResult> SendAsync(
        PushSubscriptionEntity sub, string payload, WebPushDelivery webPush, CancellationToken cancellationToken)
    {
        if (sub.Channel == PushSubscriptionEntity.ChannelApns)
        {
            if (!apple.IsAvailable || sub.ApnsToken is not { Length: > 0 } token)
                return new PushDispatchResult(DeliveryOutcome.Failed);
            var outcome = await apple.SendAlertAsync(new AppleDeviceTarget(token), PushAlert.FromPayloadJson(payload));
            return new PushDispatchResult(outcome);
        }

        var (webOutcome, error) = await webPush.SendAsync(sub, payload, cancellationToken);
        var mapped = webOutcome switch
        {
            WebPushOutcome.Delivered => DeliveryOutcome.Delivered,
            WebPushOutcome.Expired => DeliveryOutcome.TargetGone,
            _ => DeliveryOutcome.Failed,
        };
        return new PushDispatchResult(mapped, ViaWebPush: true, WebPushError: error);
    }

    /// <summary>Sends the payload to every given row at once, each on its own channel, and returns
    /// the rows to delete. A failed delivery never affects the others. The fan-out of a user
    /// without relay registrations.</summary>
    public async Task<IReadOnlyList<PushSubscriptionEntity>> SendToAllAsync(
        IEnumerable<PushSubscriptionEntity> subscriptions, string payload, WebPushDelivery webPush,
        CancellationToken cancellationToken)
    {
        var dispatch = await SendToUserAsync([.. subscriptions], [], payload, webPush, cancellationToken);
        return [.. dispatch.Subscriptions.Where(d => d.Result.RemoveSubscription).Select(d => d.Subscription)];
    }

    /// <summary>
    /// Sends one alert to everything one user can be reached on, all deliveries at once, and
    /// reports per stored row what became of it. A failed delivery never affects the others.
    /// <para>
    /// <b>The coexistence rule.</b> Every registration in <paramref name="relayRegistrations"/>
    /// (the caller passes the ones usable right now) gets the alert through the relay, exactly
    /// once. An <c>apns</c> row whose sign-in session has such a registration is the same device
    /// and is NOT pushed directly (reported as <see cref="DeliveryOutcome.Failed"/>: row kept,
    /// nothing sent on this way). Every other row is served as before: an <c>apns</c> row of
    /// another session, or of no session at all, directly; a browser row by Web Push. The choice
    /// is made before anything is sent and is not revised by an answer: an alert the relay did
    /// not take is not sent directly afterwards.
    /// </para>
    /// </summary>
    public async Task<UserAlertDispatch> SendToUserAsync(
        IReadOnlyCollection<PushSubscriptionEntity> subscriptions,
        IReadOnlyCollection<RelayRegistrationEntity> relayRegistrations,
        string payload, WebPushDelivery webPush, CancellationToken cancellationToken)
    {
        IReadOnlyCollection<RelayRegistrationEntity> viaRelay = SendsThroughRelay ? relayRegistrations : [];
        var relaySessions = viaRelay.Select(r => r.AuthSessionId).ToHashSet();
        bool ReachedThroughRelay(PushSubscriptionEntity sub) =>
            sub.Channel == PushSubscriptionEntity.ChannelApns
            && sub.AuthSessionId is { } session && relaySessions.Contains(session);

        var subscriptionSends = subscriptions.Select(async sub => new SubscriptionDelivery(sub,
            ReachedThroughRelay(sub)
                ? new PushDispatchResult(DeliveryOutcome.Failed)
                : await SendAsync(sub, payload, webPush, cancellationToken))).ToList();

        // Read once for all devices; no EF entity crosses the port.
        var alert = viaRelay.Count > 0 ? PushAlert.FromPayloadJson(payload) : null;
        var relaySends = viaRelay.Select(async registration => new RelayDelivery(registration,
            await relay!.SendAlertAsync(
                new RelayDeviceTarget(registration.Ticket, registration.ContentKey, registration.ContentKeyId),
                alert!, cancellationToken))).ToList();

        return new UserAlertDispatch(await Task.WhenAll(subscriptionSends), await Task.WhenAll(relaySends));
    }
}
