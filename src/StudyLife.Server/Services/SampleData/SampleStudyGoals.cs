// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Shared;

namespace StudyLife.Server.Services.SampleData;

/// <summary>
/// Weekly and monthly study goals a sample dataset is seeded with. When a caller passes them,
/// <see cref="SampleDataset"/> writes them into the account's settings (unless the account set its
/// own goals, see <see cref="SampleDataset.HasDefaultStudyGoals"/>) and plans the rest of the
/// current week and month up to the minimums (see <see cref="SampleDataset.PlanUpToGoals"/>), and
/// the minimums written to the account are capped at what is studied by then
/// (<see cref="CappedToStudied"/>), so the dashboard's quota tiles read "on target" at every moment
/// the dataset is seeded.
/// </summary>
public sealed record SampleStudyGoals(int WeeklyMinHours, int WeeklyMaxHours, int MonthlyMinHours, int MonthlyMaxHours)
{
    /// <summary>
    /// The sample dataset's goals, used by the public demo and by sample accounts
    /// (<see cref="SampleAccountSeeder"/>, e.g. the App Review account). They match the pace of
    /// the seeded history (about 11-12 h a week); the entity defaults (25-30 h a week, 100-130 h a
    /// month) are a full-time load the sample student never studies, so both quota tiles showed
    /// "below target".
    /// </summary>
    public static readonly SampleStudyGoals SamplePace = new(10, 14, 40, 55);

    /// <summary>The smallest goal the settings accept (1 h); anything lower reads as unset.</summary>
    private const int MinimumGoalHours = 1;

    /// <summary>
    /// These goals lowered to what is already studied at <paramref name="now"/>, so a freshly seeded
    /// account reads "on target" whatever moment it is seeded at. Progress is studied time only
    /// (<see cref="TargetStatus"/>, the one definition), so on a Monday morning or on the 1st of a
    /// month a full minimum cannot be met yet: the minimum of each window is capped at the whole
    /// hours studied so far in it (measured with <see cref="StudyMetrics.CalcTargetStatus"/> over
    /// the same windows the dashboard uses). The maximums stay, so the range remains the goal.
    /// As the planned sessions up to the full goals (<see cref="SampleDataset.PlanUpToGoals"/>) pass,
    /// the account moves on beyond that minimum. A goal is at least one hour (the settings
    /// validation, <see cref="SettingsService"/>, rejects less), so the one case that stays "below
    /// target" is a Monday or the 1st of a month before the day's first session is done, i.e.
    /// before the dataset's finished morning session (<see cref="SampleDataset.TodaysCompletedStart"/>).
    /// </summary>
    public SampleStudyGoals CappedToStudied(IReadOnlyList<StudySessionDto> sessions, DateTime now)
    {
        var weekStart = StudyMetrics.WeekStartOf(now.Date);
        var monthStart = new DateTime(now.Year, now.Month, 1);
        var week = StudyMetrics.CalcTargetStatus(sessions, weekStart, weekStart.AddDays(7), now, WeeklyMinHours, WeeklyMaxHours);
        var month = StudyMetrics.CalcTargetStatus(sessions, monthStart, DateTime.MaxValue, now, MonthlyMinHours, MonthlyMaxHours);
        return this with
        {
            WeeklyMinHours = Math.Min(WeeklyMinHours, Math.Max(MinimumGoalHours, (int)Math.Floor(week.StudiedHours))),
            MonthlyMinHours = Math.Min(MonthlyMinHours, Math.Max(MinimumGoalHours, (int)Math.Floor(month.StudiedHours))),
        };
    }
}
