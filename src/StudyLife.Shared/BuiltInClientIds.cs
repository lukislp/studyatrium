// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

namespace StudyLife.Shared;

/// <summary>
/// The ids of the OAuth clients that ship with the server (the server's BuiltInOAuthClients), for the
/// places both sides need them: the server defines the client under this id, the browser client picks
/// that client's keys out of GET api/auth/client-keys (the Alexa card in Setup).
/// </summary>
public static class BuiltInClientIds
{
    /// <summary>The StudyAtrium skill for Alexa (voice-bridge ADR 0001). Not <c>studylife-alexa</c>, the
    /// hand-registered client of the old skill.</summary>
    public const string Alexa = "studyatrium-alexa";
}
