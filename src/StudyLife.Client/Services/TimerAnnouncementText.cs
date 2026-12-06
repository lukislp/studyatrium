// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

namespace StudyLife.Client.Services;

/// <summary>The sentence for a <see cref="TimerAnnouncement"/>, from the Focus text table (all languages).</summary>
public static class TimerAnnouncementText
{
    public static string Describe(TimerAnnouncement a, I18nText.FocusText t) => a.Kind switch
    {
        TimerAnnouncementKind.FocusStarted => string.Format(t.TimerAnnounceFocus ?? "", a.Round, a.TotalRounds),
        TimerAnnouncementKind.BreakStarted => t.PhaseBreak ?? "",
        TimerAnnouncementKind.FiveMinutesLeft => t.TimerAnnounceFiveMinutes ?? "",
        _ => t.TimerAnnounceOneMinute ?? "",
    };
}
