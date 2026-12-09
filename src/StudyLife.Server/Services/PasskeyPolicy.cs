// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using Microsoft.Extensions.Options;
using StudyLife.Server.Configuration;

namespace StudyLife.Server.Services;

/// <summary>Outcome of the instance passkey policy for one freshly attested credential.</summary>
public enum PasskeyPolicyDecision
{
    Accepted,
    /// <summary>Refused because the credential is backup eligible (a synced passkey) while the
    /// instance requires device-bound ones (<c>Passkeys__RequireDeviceBound</c>).</summary>
    DeviceBoundRequired,
}

/// <summary>
/// "Is this credential acceptable under the instance policy" - the one place that knows the
/// Passkeys:RequireDeviceBound switch. Applies to NEW registrations only; sign-in with passkeys
/// that already exist is never evaluated against it.
/// </summary>
public interface IPasskeyPolicy
{
    /// <summary>True when the operator requires device-bound passkeys (steers the WebAuthn options).</summary>
    bool RequireDeviceBound { get; }

    /// <param name="isBackupEligible">The authenticator's BE flag of the attested credential.</param>
    PasskeyPolicyDecision Evaluate(bool isBackupEligible);
}

public sealed class PasskeyPolicy(IOptionsMonitor<PasskeyOptions> options) : IPasskeyPolicy
{
    public bool RequireDeviceBound => options.CurrentValue.RequireDeviceBound;

    public PasskeyPolicyDecision Evaluate(bool isBackupEligible) => Evaluate(RequireDeviceBound, isBackupEligible);

    /// <summary>The pure rule: only a backup-eligible credential under a device-bound requirement is refused.</summary>
    public static PasskeyPolicyDecision Evaluate(bool requireDeviceBound, bool isBackupEligible) =>
        requireDeviceBound && isBackupEligible ? PasskeyPolicyDecision.DeviceBoundRequired : PasskeyPolicyDecision.Accepted;
}
