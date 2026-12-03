// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

namespace StudyLife.Server.Services;

/// <summary>
/// The time zone this server runs in, as the IANA id clients and the voice bridge can use
/// (<c>GET /api/system/version</c>, <c>timeZone</c>). StudyAtrium has one zone per server (the
/// container's <c>TZ</c>, docs/ARCHITECTURE.md "Single-Timezone Invariant"); this only reports it.
/// </summary>
public interface IServerTimeZone
{
    /// <summary>The IANA id (e.g. "Europe/Berlin"), or null when the host's zone has none.</summary>
    string? IanaId { get; }
}

/// <summary>The zone the process runs in (<see cref="TimeZoneInfo.Local"/>), mapped to an IANA id.</summary>
public sealed class LocalServerTimeZone : IServerTimeZone
{
    public string? IanaId => ToIanaId(TimeZoneInfo.Local);

    /// <summary>Linux and macOS name zones by IANA id already; a Windows host (development only) names
    /// them by Windows id, which is converted. A zone that cannot be named in IANA terms gives null:
    /// no answer is better than a wrong one.</summary>
    public static string? ToIanaId(TimeZoneInfo zone)
    {
        if (zone.HasIanaId) return zone.Id;
        return TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var iana) ? iana : null;
    }
}
