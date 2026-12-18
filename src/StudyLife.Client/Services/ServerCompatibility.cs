// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Net.Http.Json;
using StudyLife.Shared;

namespace StudyLife.Client.Services;

/// <summary>
/// The one rule for which servers this client can work with. Server 5.0 moved the built-in programme
/// into a per-user copy (it now has an id) and added the programme templates endpoints; a 5.x client on
/// a 4.x server would read "no programme" and get 404s on "Start from template". The native app bundles
/// the client at a pinned release and connects it to the user's own server, which may be older, so the
/// client checks the version instead of showing a half-working setup.
/// An unknown or unreadable version counts as compatible: a wrong guess must never lock a user out.
/// </summary>
public static class ServerCompatibility
{
    /// <summary>The first server major version this client supports.</summary>
    public const int MinimumMajor = 5;

    /// <summary>The version of a server built without a release stamp (the .NET default); treated as unknown.</summary>
    private const string UnstampedVersion = "1.0.0";

    /// <summary>The oldest supported server version, as shown to the user.</summary>
    public const string MinimumVersion = "5.0.0";

    /// <summary>False only for a server whose version is readable and older than <see cref="MinimumMajor"/>.</summary>
    public static bool IsSupported(string? version) =>
        !TryGetMajor(version, out var major) || major >= MinimumMajor;

    /// <summary>Reads the major number of a semantic version ("4.23.2", "v5.1.0-rc.1", "5.0.0+abc").
    /// Pre-release and build suffixes are ignored; anything else, and an unstamped development build (1.0.0), is not a version.</summary>
    public static bool TryGetMajor(string? version, out int major)
    {
        major = 0;
        var text = version?.Trim();
        if (string.IsNullOrEmpty(text)) return false;
        if (text[0] is 'v' or 'V') text = text[1..];
        // A build without a release stamp (the .NET default 1.0.0) says nothing about the server's age.
        if (text.StartsWith(UnstampedVersion, StringComparison.Ordinal)
            && (text.Length == UnstampedVersion.Length || text[UnstampedVersion.Length] is '+' or '-')) return false;

        var digits = 0;
        while (digits < text.Length && char.IsAsciiDigit(text[digits])) digits++;
        if (digits == 0) return false;
        if (digits < text.Length && text[digits] is not ('.' or '-' or '+')) return false;
        return int.TryParse(text.AsSpan(0, digits), out major);
    }
}

/// <summary>What the client knows about the connected server's version.</summary>
public sealed record ServerCompatibilityStatus(bool IsSupported, string? Version)
{
    public static ServerCompatibilityStatus Compatible { get; } = new(true, null);
}

/// <summary>
/// Reads the server's version from the anonymous GET api/instance (the same answer the legal links
/// use) once per app session and applies <see cref="ServerCompatibility"/>. Never throws: offline, a
/// captive portal or an unreadable answer yields "compatible", and that guess is not remembered, so the
/// next call asks again.
/// </summary>
public sealed class ServerCompatibilityState(HttpClient http)
{
    private Task<ServerCompatibilityStatus>? _known;

    public async Task<ServerCompatibilityStatus> GetAsync()
    {
        var load = _known ??= LoadAsync();
        var status = await load;
        // Only a real answer is kept; a guess (offline, unreadable) is asked again next time.
        if (ReferenceEquals(status, ServerCompatibilityStatus.Compatible) && ReferenceEquals(_known, load)) _known = null;
        return status;
    }

    private async Task<ServerCompatibilityStatus> LoadAsync()
    {
        try
        {
            var info = await http.GetFromJsonAsync<InstanceInfoDto>("api/instance", StudyLifeJson.Options);
            var version = info?.Version;
            if (!ServerCompatibility.TryGetMajor(version, out _)) return ServerCompatibilityStatus.Compatible;
            return new ServerCompatibilityStatus(ServerCompatibility.IsSupported(version), version!.Trim());
        }
        catch (Exception e) when (e is HttpRequestException or System.Text.Json.JsonException
            or NotSupportedException or InvalidOperationException or OperationCanceledException)
        {
            return ServerCompatibilityStatus.Compatible;
        }
    }
}
