// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Globalization;

namespace StudyLife.Server.Services;

/// <summary>
/// The sent-reminder markers (SentReminderEntity.Key) that carry a course id, in one place: the
/// background jobs build them here, deleting a course (CourseDataCascade) and moving a course to a
/// new id (BuiltInProgrammeUpgrade) read them here. Every such key has the shape
/// "{prefix}{courseId}:{rest}".
/// </summary>
public static class CourseReminderKeys
{
    /// <summary>Course goal deadline reminder: "coursegoal:{courseId}:reminder{days}d".</summary>
    public const string GoalPrefix = "coursegoal:";

    /// <summary>"Almost done" nudge: "coursealmostdone:{courseId}:{weekId}".</summary>
    public const string AlmostDonePrefix = "coursealmostdone:";

    /// <summary>Per-course inactivity reminder: "courseinactivity:{courseId}:{yyyyMMdd}".</summary>
    public const string InactivityPrefix = "courseinactivity:";

    public static readonly IReadOnlyList<string> Prefixes = new[] { GoalPrefix, AlmostDonePrefix, InactivityPrefix };

    public static string Goal(int courseId, int reminderDays) =>
        string.Create(CultureInfo.InvariantCulture, $"{GoalPrefix}{courseId}:reminder{reminderDays}d");

    public static string AlmostDone(int courseId, string weekId) =>
        string.Create(CultureInfo.InvariantCulture, $"{AlmostDonePrefix}{courseId}:{weekId}");

    public static string Inactivity(int courseId, DateTime day) =>
        string.Create(CultureInfo.InvariantCulture, $"{InactivityPrefix}{courseId}:{day:yyyyMMdd}");

    /// <summary>The key prefix of every goal reminder of one course ("coursegoal:{courseId}:").</summary>
    public static string GoalPrefixOf(int courseId) =>
        string.Create(CultureInfo.InvariantCulture, $"{GoalPrefix}{courseId}:");

    /// <summary>The course id a course-keyed marker carries; false for every other key.</summary>
    public static bool TryParseCourseId(string key, out int courseId)
    {
        courseId = 0;
        foreach (var prefix in Prefixes)
        {
            if (!key.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var end = key.IndexOf(':', prefix.Length);
            return end > prefix.Length
                && int.TryParse(key.AsSpan(prefix.Length, end - prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out courseId);
        }
        return false;
    }

    /// <summary>The same marker for <paramref name="newCourseId"/>; the key unchanged when it carries no course id.</summary>
    public static string WithCourseId(string key, int newCourseId)
    {
        if (!TryParseCourseId(key, out _)) return key;
        var prefix = Prefixes.First(p => key.StartsWith(p, StringComparison.Ordinal));
        var rest = key[key.IndexOf(':', prefix.Length)..];
        return string.Create(CultureInfo.InvariantCulture, $"{prefix}{newCourseId}{rest}");
    }
}
