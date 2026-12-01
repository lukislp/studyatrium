// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Text;
using Microsoft.Extensions.Options;
using PushRelay.Client;
using PushRelay.Client.Adapters;
using StudyLife.Server.Configuration;
using StudyLife.Server.Services.Outbound;

namespace StudyLife.Server.Services.Push;

/// <summary>
/// Delivers alerts through the push relay with the relay's client library (git submodule
/// external/push-relay): the only class of the server that uses the library for sending. The
/// library encrypts the text for the device and signs the envelope; this class decides what is
/// sent (urgency, lifetime, the text that fits), sends it once, and turns every answer of the
/// contract (relay.v1, section 7 and 7.2) into what the caller does with the stored registration.
/// <para>
/// One alert is at most one notification: an attempt whose fate is unknown (no answer, a timeout,
/// <c>unavailable</c> with <c>handed_off: true</c>) is never repeated. The only second request
/// this class ever makes is the one the contract allows after <c>clock_skew</c>, which the relay
/// provably refused before handing anything on.
/// </para>
/// <para>
/// Nothing a log entry, an exception or <c>ToString()</c> of this class shows contains a ticket,
/// a content key, a title, a body or an envelope: log lines carry fixed words of the contract
/// (result, reason, cause), numbers and durations only.
/// </para>
/// </summary>
public sealed class RelayDevicePush : IRelayDevicePush, IDisposable
{
    /// <summary>Whole send of one alert, the clock-skew correction included. Half of
    /// <see cref="WebPushDelivery.RequestTimeout"/>: the deliveries of one alert run side by
    /// side, so the caller (a user's web request for the new-record push, the worker's per-user
    /// budget otherwise) waits for the slowest one, and the relay must never be that one - a
    /// request already waits up to the Web Push timeout today.</summary>
    public static readonly TimeSpan SendTimeout = WebPushDelivery.RequestTimeout / 2;

    /// <summary>Name resolution, TCP connect and TLS of one connection to the relay.</summary>
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(3);

    /// <summary>How long the push provider keeps an alert for a device that is offline: one day.
    /// A reminder or a report that could not be delivered within a day is no longer worth showing.</summary>
    internal const int AlertTtlSeconds = 86400;

    /// <summary>relay.v1, section 7: a relay time further than this from the server's own clock
    /// is not used for a correction.</summary>
    private const long MaxClockCorrectionSeconds = 86400;

    /// <summary>relay.v1, section 9: a content key is 32 bytes.</summary>
    private const int ContentKeyBytes = 32;

    private static readonly TimeSpan NoticeInterval = TimeSpan.FromMinutes(1);

    private readonly Func<ServerIdentity?> _identity;
    private readonly Func<ServerIdentity, RelayClient> _createClient;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private readonly TimeSpan _sendTimeout;
    private readonly ThrottledNotice _rateLimited;
    private readonly ThrottledNotice _clockSkew;
    private readonly Lock _clientGate = new();
    private RelayClient? _client;
    private HttpClient? _http;

    /// <summary>The production adapter: the server's relay identity and the configured relay.
    /// Nothing is built - no HttpClient, no client - until the first alert is sent, and nothing
    /// ever while the integration is off.</summary>
    public RelayDevicePush(PushRelayIdentityProvider identity, IOptions<PushRelayOptions> options,
        ILogger<RelayDevicePush> logger, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(identity);
        // Read once, like the identity: the integration is settled at startup.
        var relay = options.Value;
        _identity = () => identity.Identity;
        _logger = logger;
        _time = timeProvider ?? TimeProvider.System;
        _sendTimeout = SendTimeout;
        _rateLimited = new ThrottledNotice(_time, NoticeInterval);
        _clockSkew = new ThrottledNotice(_time, NoticeInterval);
        _createClient = serverIdentity =>
        {
            // PushRelay:BaseUrl is operator configuration (validated at startup: https, a host and
            // nothing else). The client reaches that one host and the library's transport posts
            // to its /v1/push only, reading at most its response cap.
            _http = new HttpClient(OperatorHostHttp.CreateHandler(ConnectTimeout), disposeHandler: true)
            {
                Timeout = Timeout.InfiniteTimeSpan, // the transport bounds every request itself
            };
            var transport = new HttpRelayTransport(_http, new Uri(relay.BaseUrl!),
                new HttpRelayTransportOptions { Timeout = SendTimeout });
            return new RelayClient(serverIdentity, relay.AppId!, transport, new Clock(_time), new SystemRandomSource());
        };
    }

    /// <summary>For tests: any identity source, transport, clock and random source.</summary>
    internal RelayDevicePush(Func<ServerIdentity?> identity, string appId, IRelayTransport transport,
        IRandomSource random, ILogger logger, TimeProvider timeProvider, TimeSpan? sendTimeout = null)
    {
        _identity = identity;
        _logger = logger;
        _time = timeProvider;
        _sendTimeout = sendTimeout ?? SendTimeout;
        _rateLimited = new ThrottledNotice(_time, NoticeInterval);
        _clockSkew = new ThrottledNotice(_time, NoticeInterval);
        _createClient = serverIdentity => new RelayClient(serverIdentity, appId, transport, new Clock(_time), random);
    }

    public bool IsAvailable => _identity() is not null;

    public async Task<DeliveryOutcome> SendAlertAsync(RelayDeviceTarget target, PushAlert alert, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(alert);
        if (Client() is not { } client) return DeliveryOutcome.Failed;

        try
        {
            // A stored value the library does not accept can never be sent: the registration is
            // unusable, exactly as if the relay had refused it. (The hand-over validates the same
            // syntax, so this is a damaged row.)
            if (!Ticket.TryParse(target.Ticket, out var ticket)
                || target.ContentKey.Length != ContentKeyBytes
                || !RelayContractSyntax.IsContentKeyId(target.ContentKeyId))
            {
                _logger.LogWarning("A stored push relay registration is not usable (ticket, content key or key id has the wrong shape); it is removed.");
                return DeliveryOutcome.TargetGone;
            }

            PushRequest request;
            try
            {
                using var contentKey = ContentKey.Create(target.ContentKeyId, target.ContentKey.Span);
                var (title, body) = RelayAlertText.Fit(alert);
                request = client.CreateAlert(ticket, contentKey, new AlertContent(title, body),
                    new Delivery(Urgency.Normal, AlertTtlSeconds));
            }
            catch (ArgumentException ex)
            {
                // The library names the rule and never the value (clients/BEHAVIOUR.md, 3 and 7);
                // only the parameter is logged anyway. Text that does not fit is a bug of
                // RelayAlertText, a refused key id a damaged row.
                _logger.LogError("An alert could not be built for the push relay (refused: {Parameter}); it was not sent.", ex.ParamName);
                return DeliveryOutcome.Failed;
            }

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(_sendTimeout);

            var outcome = await client.SendAsync(client.Sign(request), deadline.Token);
            if (outcome is PushOutcome.ClockSkew skew)
                outcome = await RetryOnceWithRelayTimeAsync(client, request, skew, deadline.Token);
            return Map(outcome);
        }
        catch (OperationCanceledException)
        {
            // The caller's budget ran out, or this class's own deadline did. Either way the alert
            // may be on its way and is not sent again. A used-up budget is the caller's to report.
            if (!cancellationToken.IsCancellationRequested)
                _logger.LogWarning("The push relay did not answer within {Timeout}; the alert is not sent again.", _sendTimeout);
            return DeliveryOutcome.Failed;
        }
        catch (Exception ex)
        {
            // Never the exception itself: only its type reaches the log.
            _logger.LogError("Sending an alert through the push relay failed unexpectedly ({ExceptionType}); it is not sent again.", ex.GetType().Name);
            return DeliveryOutcome.Failed;
        }
    }

    /// <summary>The one-shot correction of relay.v1, section 7: the same request (same id, same
    /// ciphertext) signed again with the relay's time as the reference, sent once. No offset is
    /// kept: the next alert is signed with the server's own clock again.</summary>
    private async Task<PushOutcome> RetryOnceWithRelayTimeAsync(
        RelayClient client, PushRequest request, PushOutcome.ClockSkew skew, CancellationToken cancellationToken)
    {
        var answeredAt = _time.GetTimestamp();
        var difference = skew.RelayTime - _time.GetUtcNow().ToUnixTimeSeconds();
        if (Math.Abs(difference) > MaxClockCorrectionSeconds)
        {
            _logger.LogError("The push relay refused an alert for its timestamp and named a time more than a day from this server's clock; no correction is made and the alert was not delivered. Check the server clock.");
            return skew;
        }

        if (_clockSkew.Record(out var count))
            _logger.LogWarning(
                "This server's clock differs from the push relay's by about {Seconds} seconds ({Count} alert(s) since the last notice were refused for it and sent again once with the relay's time). Fix the server clock (NTP).",
                difference, count);

        var waited = (long)_time.GetElapsedTime(answeredAt).TotalSeconds;
        var second = await client.SendAsync(client.Sign(request, skew.RelayTime + waited), cancellationToken);
        if (second is PushOutcome.ClockSkew)
            _logger.LogError("The push relay refused an alert for its timestamp a second time, after the one allowed correction; it was not delivered.");
        return second;
    }

    /// <summary>relay.v1, section 7 and 7.2, for an alert.</summary>
    private DeliveryOutcome Map(PushOutcome outcome)
    {
        switch (outcome)
        {
            case PushOutcome.Accepted:
                return DeliveryOutcome.Delivered;

            // The device is gone (token_invalid), or the ticket is not, or no longer, this
            // server's (ticket_invalid): the registration will never work again.
            case PushOutcome.TokenInvalid:
            case PushOutcome.TicketInvalid:
                return DeliveryOutcome.TargetGone;

            case PushOutcome.TicketExpired:
                return DeliveryOutcome.TargetExpired;

            case PushOutcome.Rejected rejected:
                // A defect of this server's request or configuration, never of the device.
                _logger.LogError(
                    "The push relay rejected an alert: {Reason}. This is a defect of this server's request or its PushRelay configuration; the alert was not delivered and is not sent again.",
                    WireName(rejected.Reason));
                return DeliveryOutcome.Failed;

            case PushOutcome.ClockSkew:
                return DeliveryOutcome.Failed; // reported where it was decided

            case PushOutcome.RateLimited:
            // The edge answers its own limit with HTTP 429; the pinned library reads every
            // status but 200 as "no answer", so the status is the only sign of it here.
            case PushOutcome.NoAnswer { HttpStatus: 429 }:
                if (_rateLimited.Record(out var count))
                    _logger.LogWarning(
                        "The push relay answered rate_limited: {Count} alert(s) since the last notice were not delivered and are not sent again.",
                        count);
                return DeliveryOutcome.Failed;

            case PushOutcome.Unavailable unavailable:
                _logger.LogWarning("The push relay could not take an alert (unavailable, handed_off: {HandedOff}); it is not sent again.", unavailable.HandedOff);
                return DeliveryOutcome.Failed;

            case PushOutcome.NoAnswer noAnswer:
                _logger.LogWarning("The push relay gave no usable answer for an alert ({Cause}, HTTP status {Status}); it may be on its way and is not sent again.",
                    noAnswer.Cause, noAnswer.HttpStatus);
                return DeliveryOutcome.Failed;

            default:
                _logger.LogError("The push relay client reported an outcome this server does not know ({Outcome}).", outcome.GetType().Name);
                return DeliveryOutcome.Failed;
        }
    }

    /// <summary>The reason as the contract spells it (section 7.1): <c>urgency_not_allowed</c>.</summary>
    internal static string WireName(RejectReason reason)
    {
        var name = reason.ToString();
        var wire = new StringBuilder(name.Length + 4);
        foreach (var c in name)
        {
            if (char.IsUpper(c) && wire.Length > 0) wire.Append('_');
            wire.Append(char.ToLowerInvariant(c));
        }
        return wire.ToString();
    }

    private RelayClient? Client()
    {
        if (_client is { } ready) return ready;
        if (_identity() is not { } identity) return null;
        lock (_clientGate)
            return _client ??= _createClient(identity);
    }

    public void Dispose() => _http?.Dispose();

    /// <summary>Redacted by construction: nothing but whether the way is available.</summary>
    public override string ToString() => IsAvailable ? "RelayDevicePush { on }" : "RelayDevicePush { off }";

    /// <summary>The client library's clock port over the server's <see cref="TimeProvider"/>.</summary>
    private sealed class Clock(TimeProvider time) : IClock
    {
        public long UnixSeconds() => time.GetUtcNow().ToUnixTimeSeconds();
    }
}
