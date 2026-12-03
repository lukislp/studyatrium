// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Shared;

namespace StudyLife.Client.Services;

/// <summary>What the StudyAtrium skill for Alexa can use, in the words of the Alexa card. One area per
/// group of scopes of the server's built-in client (BuiltInOAuthClients.Alexa); a scope added there
/// needs its area here.</summary>
public enum AlexaAccess
{
    /// <summary>Courses.GetAll</summary>
    Courses,

    /// <summary>TimerState.Get (read only)</summary>
    Timer,

    /// <summary>Sessions.GetHistory, Sessions.GetAll</summary>
    StudyTime,

    /// <summary>CourseGoals.GetAll</summary>
    CourseGoals,

    /// <summary>StudyPrograms.GetAll, StudyPrograms.Get, Metrics.GetSummary (program progress)</summary>
    StudyPrograms,

    /// <summary>Notes.Search, Notes.GetAll, Notes.Create (the only write)</summary>
    Notes,
}

/// <summary>One linked Alexa account: one API key of the built-in client (one key per link).</summary>
public sealed record AlexaLink(int Id, DateTime CreatedAt);

/// <summary>
/// Everything the Alexa card shows. Pure, like <see cref="ConnectedServicesView"/>: the card only renders.
/// <see cref="Offered"/> is the server's <c>alexa</c> capability (Alexa__Enabled); the links are the
/// user's keys of <see cref="BuiltInClientIds.Alexa"/>, listed even while the server has Alexa off
/// (the keys are refused then, but kept and revocable).
/// </summary>
public sealed record AlexaSkillView(bool Offered, IReadOnlyList<AlexaLink> Links)
{
    /// <summary>The areas the skill can use, in the order the card lists them.</summary>
    public static IReadOnlyList<AlexaAccess> Access { get; } =
    [
        AlexaAccess.Courses,
        AlexaAccess.Timer,
        AlexaAccess.StudyTime,
        AlexaAccess.CourseGoals,
        AlexaAccess.StudyPrograms,
        AlexaAccess.Notes,
    ];

    /// <summary>True for a key of the built-in Alexa client. The old skill's hand-registered client is
    /// not one: it stays an ordinary add-on.</summary>
    public static bool IsAlexaKey(ClientApiKeyListItemDto key) =>
        string.Equals(key.ClientId, BuiltInClientIds.Alexa, StringComparison.Ordinal);

    /// <param name="offered">The capability <c>alexa</c>.</param>
    /// <param name="keys">GET api/auth/client-keys (null when it could not be loaded: no rows).</param>
    public static AlexaSkillView From(bool offered, IEnumerable<ClientApiKeyListItemDto>? keys) => new(
        offered,
        (keys ?? [])
            .Where(IsAlexaKey)
            .OrderBy(k => k.CreatedAt)
            .ThenBy(k => k.Id)
            .Select(k => new AlexaLink(k.Id, k.CreatedAt))
            .ToList());
}
