// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Text.Json;
using System.Text.Json.Serialization;

namespace StudyLife.Server.Services.Push;

/// <summary>
/// Builds the payload JSON every alert type hands to the push layer: <c>{"title":...,"body":...,"dest":...}</c>
/// (<c>dest</c> only when set). Web Push sends it as is, the push relay path reads it back through
/// <see cref="PushAlert.FromPayloadJson"/>, so both channels share one construction.
/// </summary>
public static class PushPayload
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>The payload of one alert. <paramref name="destination"/> is a <see cref="PushDestination"/> name
    /// (a bug, not a runtime condition, when it is not valid).</summary>
    public static string Build(string title, string body, string? destination)
    {
        if (destination is not null && !PushDestination.IsValid(destination))
            throw new ArgumentException("A destination is a name of the relay's syntax (see PushDestination).", nameof(destination));
        return JsonSerializer.Serialize(new Shape(title, body, destination), Options);
    }

    private sealed record Shape(string Title, string Body, string? Dest);
}
