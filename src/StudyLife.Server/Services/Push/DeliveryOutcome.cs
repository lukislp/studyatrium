// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

namespace StudyLife.Server.Services.Push;

/// <summary>What a caller does with the stored row after one delivery attempt.</summary>
public enum DeliveryOutcome
{
    /// <summary>The push was accepted for delivery.</summary>
    Delivered,

    /// <summary>The device or registration no longer exists (app uninstalled, token revoked or
    /// malformed): delete the stored row, it will never work again.</summary>
    TargetGone,

    /// <summary>The attempt failed or was not possible (transient error, channel not set up): keep
    /// the row and do not retry this push.</summary>
    Failed,

    /// <summary>The registration is known but its credential has run out (a push relay ticket past
    /// its lifetime): keep the row, do not retry this push and send nothing more to it until the
    /// device has renewed it. Only the relay way produces this; the direct Apple way never does.</summary>
    TargetExpired,
}
