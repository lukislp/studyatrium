// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

namespace StudyLife.Client.Services;

/// <summary>
/// Speaks the focus timer to a screen reader on EVERY page (WCAG 4.1.3), not only on the Focus page.
/// It lives as long as the signed-in session (scoped, like <see cref="TimerService"/>), listens to the
/// ticks of this device's timer, lets <see cref="TimerAnnouncementPolicy"/> decide what is worth saying
/// and hands the localised sentence to <see cref="LiveAnnouncer"/> (the layout's polite live region).
/// A timer running on another device is not mirrored here: only this device's own timer ticks.
/// The localisation is supplied by the <see cref="Shared.TimerAnnouncerHost"/> adapter, which owns the
/// text table; this class has no Blazor or i18n dependency.
/// </summary>
public sealed class TimerAnnouncer : IDisposable
{
    private readonly TimerService _timer;
    private readonly LiveAnnouncer _announcer;
    private readonly object _lock = new();
    private TimerAnnouncementPolicy _policy = new();
    private Func<TimerAnnouncement, string?>? _describe;

    public TimerAnnouncer(TimerService timer, LiveAnnouncer announcer)
    {
        _timer = timer;
        _announcer = announcer;
    }

    /// <summary>Starts listening. The policy begins fresh and is seeded with the timer's current state,
    /// so attaching (sign-in, a reconnect that rebuilds the layout) never announces what is already
    /// going on, only what changes afterwards. Calling it again replaces the text provider.</summary>
    public void Attach(Func<TimerAnnouncement, string?> describe)
    {
        lock (_lock)
        {
            var wasAttached = _describe is not null;
            _describe = describe;
            _policy = new TimerAnnouncementPolicy();
            if (_timer.CurrentMode is { } mode)
                _policy.Observe(_timer.SecondsLeft, _timer.IsBreak, _timer.CurrentRound, mode.Rounds, _timer.IsRunning);
            if (!wasAttached) _timer.OnTick += OnTick;
        }
    }

    /// <summary>Stops listening (the layout was left, e.g. on sign-out).</summary>
    public void Detach()
    {
        lock (_lock)
        {
            if (_describe is null) return;
            _describe = null;
            _timer.OnTick -= OnTick;
        }
    }

    private void OnTick(int secondsLeft, bool isBreak, int round, bool isRunning)
    {
        IReadOnlyList<TimerAnnouncement> spoken;
        Func<TimerAnnouncement, string?>? describe;
        lock (_lock)
        {
            describe = _describe;
            if (describe is null) return;
            spoken = _policy.Observe(secondsLeft, isBreak, round, _timer.CurrentMode?.Rounds ?? 1, isRunning);
        }
        foreach (var announcement in spoken)
            _announcer.Polite(describe(announcement));
    }

    public void Dispose() => Detach();
}
