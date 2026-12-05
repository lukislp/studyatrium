// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using Bunit;
using StudyLife.Client.Components.Dashboard;
using StudyLife.Client.Services;

namespace StudyLife.Client.Tests;

/// <summary>
/// The weekday chips of the dashboard "today" card: the server names a day with the invariant English "ddd"
/// abbreviation, the card shows (and speaks) the name in the UI language from LocalDate's Intl-backed names.
/// The strip is the last seven days ending today, so it has no "first day of the week" to honour.
/// </summary>
[Collection(LocalDateStateCollection.Name)]
public class DashboardTodayRingCardTests : IDisposable
{
    private readonly string _language = LocalDate.Language;
    private readonly BunitContext _ctx = new();

    public void Dispose()
    {
        LocalDate.ResetNames();
        LocalDate.Language = _language;
        _ctx.Dispose();
    }

    private static DateNames Names(string[] shortDays) => new(
        shortDays, shortDays.Select(d => d + "-long").ToArray(),
        Enumerable.Range(1, 12).Select(m => $"m{m}").ToArray(), Enumerable.Range(1, 12).Select(m => $"month{m}").ToArray());

    private static readonly List<DashboardTodayRingCard.DayDot> Strip =
        [new("Sat", false, false), new("Sun", true, false), new("Mon", true, true)];

    [Theory]
    [InlineData("de", new[] { "So", "Mo", "Di", "Mi", "Do", "Fr", "Sa" }, new[] { "Sa", "So", "Mo" })]
    [InlineData("en", new[] { "Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat" }, new[] { "Sat", "Sun", "Mon" })]
    [InlineData("zh", new[] { "周日", "周一", "周二", "周三", "周四", "周五", "周六" }, new[] { "周六", "周日", "周一" })]
    public void The_chips_show_the_weekday_in_the_ui_language(string language, string[] namesBySunday, string[] expected)
    {
        LocalDate.ApplyNames(language, Names(namesBySunday));

        var cut = _ctx.Render<DashboardTodayRingCard>(p => p
            .Add(c => c.StudiedText, "studied").Add(c => c.NotStudiedText, "not studied").Add(c => c.TodayText, "today")
            .Add(c => c.StreakStrip, Strip));

        Assert.Equal(expected, cut.FindAll(".streak-label").Select(e => e.TextContent).ToArray());
        // The screen-reader text names the same localized day, then today/studied.
        var spoken = cut.FindAll(".streak-day .visually-hidden").Select(e => e.TextContent).ToArray();
        Assert.Equal([$"{expected[0]}, not studied", $"{expected[1]}, studied", $"{expected[2]}, today, studied"], spoken);
    }

    [Fact]
    public void Without_loaded_names_the_invariant_abbreviation_stays_and_unknown_text_is_untouched()
    {
        LocalDate.ResetNames();
        Assert.Equal("Mon", LocalDate.WeekdayFromInvariantAbbreviation("Mon"));
        Assert.Equal("???", LocalDate.WeekdayFromInvariantAbbreviation("???"));
    }
}
