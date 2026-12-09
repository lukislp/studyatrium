// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Text.RegularExpressions;

namespace StudyLife.Server.Services.Push;

/// <summary>
/// The page a tap on a push notification opens, named and never a URL. The server sends one of
/// these names per alert type; the receiver (the iOS app, the service worker) maps the name to a
/// route through its own allowlist and ignores a name it does not know. Opening a page never
/// starts anything. The names follow the push relay's destination rule (1 to 32 characters of
/// a-z, 0-9 and "-", starting with a letter); the service workers
/// (<c>service-worker.js</c> and <c>service-worker.published.js</c>) keep the matching
/// allowlist, pinned by a test.
/// </summary>
public static class PushDestination
{
    /// <summary>The calendar (/calendar): a session reminder.</summary>
    public const string Calendar = "calendar";

    /// <summary>The focus timer page (/focus): nudges to start studying.</summary>
    public const string Focus = "focus";

    /// <summary>The course setup page (/setup): course goals and per-course alerts.</summary>
    public const string Courses = "courses";

    /// <summary>The statistics page (/auswertung): goals, recaps, achievements and records.</summary>
    public const string Stats = "stats";

    /// <summary>Every name the server may send.</summary>
    public static readonly IReadOnlyList<string> All = [Calendar, Focus, Courses, Stats];

    private static readonly Regex Syntax = new(@"^[a-z][a-z0-9-]{0,31}\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    /// <summary>True when <paramref name="name"/> is a syntactically valid destination name (the
    /// relay's rule). It does not mean the receiver knows the name.</summary>
    public static bool IsValid(string? name) => name is not null && Syntax.IsMatch(name);
}
