// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using StudyLife.Server.Services;
using StudyLife.Shared;

namespace StudyLife.Server.Tests;

/// <summary>
/// The opt-in <c>limit</c>/<c>content</c> parameters of GET /api/notes and /api/notes/search
/// (<see cref="ListLimit"/>): a small client (the voice bridge caps every answer) gets a count, a
/// few titles or the next rows instead of a whole list, and a request without them is answered as
/// before. Own class, so its notes are the only ones the expected totals have to account for
/// beside each other; every expectation is still derived from the unlimited list, not hard-coded.
/// </summary>
public class NotesListLimitTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly HttpClient _client;

    public NotesListLimitTests(CustomWebApplicationFactory factory) => _client = factory.CreateClient();

    private async Task<NoteDto> CreateAsync(string title, string content)
    {
        var response = await _client.PostAsJsonAsync("/api/notes", new NoteDto { Title = title, Content = content });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<NoteDto>())!;
    }

    private async Task<(List<NoteDto> Notes, int? Total)> GetAsync(string url)
    {
        var response = await _client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        int? total = response.Headers.TryGetValues(ListLimit.TotalCountHeader, out var values)
            ? int.Parse(values.Single(), CultureInfo.InvariantCulture)
            : null;
        return ((await response.Content.ReadFromJsonAsync<List<NoteDto>>())!, total);
    }

    [Fact]
    public async Task GetAll_WithoutParameters_IsUnchanged_FullContentAndNoTotalHeader()
    {
        var note = await CreateAsync("Unverändert", "Der volle Text bleibt.");

        var (notes, total) = await GetAsync("/api/notes");

        Assert.Null(total);
        Assert.Equal("Der volle Text bleibt.", notes.Single(n => n.Id == note.Id).Content);
    }

    [Fact]
    public async Task GetAll_LimitZero_ReturnsNoNotesAndTheTotal()
    {
        await CreateAsync("Eins", "a");
        await CreateAsync("Zwei", "b");
        var (all, _) = await GetAsync("/api/notes");

        var (notes, total) = await GetAsync("/api/notes?limit=0");

        Assert.Empty(notes);
        Assert.Equal(all.Count, total);
    }

    [Fact]
    public async Task GetAll_Limit_KeepsTheMostRecentlyUpdatedNotes()
    {
        await CreateAsync("Älter", "a");
        await CreateAsync("Neuer", "b");
        var (all, _) = await GetAsync("/api/notes");

        var (notes, total) = await GetAsync("/api/notes?limit=2");

        Assert.Equal(all.Take(2).Select(n => n.Id), notes.Select(n => n.Id));
        Assert.Equal(all.Count, total);
    }

    [Fact]
    public async Task GetAll_LimitLargerThanTheList_ReturnsAllWithTheTotal()
    {
        await CreateAsync("Einzige", "a");
        var (all, _) = await GetAsync("/api/notes");

        var (notes, total) = await GetAsync("/api/notes?limit=100000");

        Assert.Equal(all.Select(n => n.Id), notes.Select(n => n.Id));
        Assert.Equal(all.Count, total);
    }

    [Fact]
    public async Task GetAll_NegativeLimit_CountsAsZero()
    {
        await CreateAsync("Negativ", "a");
        var (all, _) = await GetAsync("/api/notes");

        var (notes, total) = await GetAsync("/api/notes?limit=-5");

        Assert.Empty(notes);
        Assert.Equal(all.Count, total);
    }

    [Fact]
    public async Task GetAll_ContentFalse_LeavesContentEmptyAndKeepsTheRest()
    {
        var note = await CreateAsync("Mit Titel", new string('x', 5000));

        var (notes, total) = await GetAsync("/api/notes?content=false");

        Assert.Null(total); // no limit, no header
        var light = notes.Single(n => n.Id == note.Id);
        Assert.Equal("", light.Content);
        Assert.Equal("Mit Titel", light.Title);
        Assert.Equal(note.UpdatedAt, light.UpdatedAt);
    }

    [Fact]
    public async Task Search_LimitAndContentFalse_ReturnsTheBestHitsAsTitlesAndCountsEveryHit()
    {
        var unique = "Laplacetransformation" + Guid.NewGuid().ToString("N")[..8];
        await CreateAsync($"Eins {unique}", "Volltext eins");
        await CreateAsync($"Zwei {unique}", "Volltext zwei");
        await CreateAsync("Drei", $"Der Begriff {unique} steht im Text.");
        var (hits, _) = await GetAsync($"/api/notes/search?q={unique}");
        Assert.Equal(3, hits.Count);

        var (notes, total) = await GetAsync($"/api/notes/search?q={unique}&limit=2&content=false");

        Assert.Equal(3, total);
        Assert.Equal(hits.Take(2).Select(n => n.Id), notes.Select(n => n.Id));
        Assert.All(notes, n => Assert.Equal("", n.Content));
        Assert.All(notes, n => Assert.NotEqual("", n.Title));
    }

    [Fact]
    public async Task Search_WithoutParameters_IsUnchanged()
    {
        var unique = "Eigenwertproblem" + Guid.NewGuid().ToString("N")[..8];
        await CreateAsync("Lineare Algebra", $"Ein {unique} im Text.");

        var (notes, total) = await GetAsync($"/api/notes/search?q={unique}");

        Assert.Null(total);
        Assert.Equal($"Ein {unique} im Text.", Assert.Single(notes).Content);
    }

    [Fact]
    public async Task Search_EmptyQueryWithLimit_ReturnsAnEmptyPageWithTotalZero()
    {
        var (notes, total) = await GetAsync("/api/notes/search?q=&limit=5");

        Assert.Empty(notes);
        Assert.Equal(0, total);
    }
}

/// <summary>
/// The opt-in <c>from</c>/<c>limit</c> parameters of GET /api/sessions: the next sessions from a
/// point in time, in start order, without the full unbounded list. Each test works in its own
/// window far in the future, so the class's sessions never meet (the server refuses overlaps).
/// </summary>
public class SessionsListLimitTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly HttpClient _client;

    public SessionsListLimitTests(CustomWebApplicationFactory factory) => _client = factory.CreateClient();

    private static int _window;

    /// <summary>A whole-hour start of a window of its own, ten days apart from every other one.</summary>
    private static DateTime NewWindow() =>
        DateTime.Today.AddYears(20).AddDays(Interlocked.Increment(ref _window) * 10).AddHours(8);

    private static string Naive(DateTime t) => t.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);

    private async Task<StudySessionDto> CreateAsync(DateTime start, int? courseId = null)
    {
        var response = await _client.PostAsJsonAsync("/api/sessions", new StudySessionDto
        {
            CourseId = courseId ?? SeededProgramme.Id(1),
            CourseName = "Analysis 1",
            StartTime = start,
            EndTime = start.AddMinutes(45),
            TimerModeId = 1,
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<StudySessionDto>())!;
    }

    private async Task<(List<StudySessionDto> Sessions, int? Total)> GetAsync(string url)
    {
        var response = await _client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        int? total = response.Headers.TryGetValues(ListLimit.TotalCountHeader, out var values)
            ? int.Parse(values.Single(), CultureInfo.InvariantCulture)
            : null;
        return ((await response.Content.ReadFromJsonAsync<List<StudySessionDto>>())!, total);
    }

    [Fact]
    public async Task FromAndLimitOne_ReturnsTheNextSessionAndCountsTheMatches()
    {
        var start = NewWindow();
        await CreateAsync(start.AddHours(-2)); // before `from`: not a match
        var third = await CreateAsync(start.AddHours(5));
        var first = await CreateAsync(start.AddHours(1));
        await CreateAsync(start.AddHours(3));
        var (later, _) = await GetAsync($"/api/sessions?from={Naive(start)}");

        var (sessions, total) = await GetAsync($"/api/sessions?from={Naive(start)}&limit=1");

        Assert.Equal(first.Id, Assert.Single(sessions).Id);
        Assert.Equal(later.Count, total);
        Assert.Contains(later, s => s.Id == third.Id);
    }

    [Fact]
    public async Task From_IsInclusive_OrdersByStart_AndSendsNoTotalWithoutLimit()
    {
        var start = NewWindow();
        var early = await CreateAsync(start.AddMinutes(-46)); // ends a minute before `from`
        var atFrom = await CreateAsync(start);
        var after = await CreateAsync(start.AddHours(2));

        var (sessions, total) = await GetAsync($"/api/sessions?from={Naive(start)}");

        Assert.Null(total);
        Assert.DoesNotContain(sessions, s => s.Id == early.Id);
        var ids = sessions.Select(s => s.Id).ToList();
        Assert.True(ids.IndexOf(atFrom.Id) is 0, "the session starting exactly at `from` is the first match");
        Assert.True(ids.IndexOf(after.Id) > 0);
        Assert.Equal(sessions.OrderBy(s => s.StartTime).Select(s => s.Id), ids);
    }

    [Fact]
    public async Task LimitZero_ReturnsNoSessionsAndTheTotal()
    {
        var start = NewWindow();
        await CreateAsync(start);
        var (later, _) = await GetAsync($"/api/sessions?from={Naive(start)}");

        var (sessions, total) = await GetAsync($"/api/sessions?from={Naive(start)}&limit=0");

        Assert.Empty(sessions);
        Assert.Equal(later.Count, total);
    }

    [Fact]
    public async Task WithoutParameters_IsUnchanged_TheFullListWithoutTotal()
    {
        var start = NewWindow();
        var past = await CreateAsync(start.AddYears(-40));
        var future = await CreateAsync(start);

        var (sessions, total) = await GetAsync("/api/sessions");

        Assert.Null(total);
        Assert.Contains(sessions, s => s.Id == past.Id);
        Assert.Contains(sessions, s => s.Id == future.Id);
    }

    [Fact]
    public async Task FromAfterEverySession_ReturnsAnEmptyList()
    {
        var (sessions, total) = await GetAsync($"/api/sessions?from={Naive(DateTime.Today.AddYears(500))}&limit=1");

        Assert.Empty(sessions);
        Assert.Equal(0, total);
    }
}
