// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Globalization;
using Microsoft.AspNetCore.Mvc;

namespace StudyLife.Server.Services;

/// <summary>
/// The first <c>Items</c> of a list a caller limited with <c>?limit=</c>, and how many items
/// matched before the limit (<c>Total</c>). Without a limit <c>Items</c> is the whole list and
/// <c>Total</c> its length. A small client (the voice bridge, which caps every answer) reads a
/// count or the first few rows without loading a whole list it only counts.
/// </summary>
public sealed record ListPage<T>(List<T> Items, int Total);

/// <summary>The opt-in list limit shared by <c>GET /api/notes</c>, <c>GET /api/notes/search</c> and
/// <c>GET /api/sessions</c>: one rule for clamping it and one header for the total.</summary>
public static class ListLimit
{
    /// <summary>Response header with <see cref="ListPage{T}.Total"/>, sent whenever the request
    /// carried <c>limit</c>. The JSON body keeps its array shape, so the parameter is additive.</summary>
    public const string TotalCountHeader = "X-Total-Count";

    /// <summary>A negative limit counts as 0 (only the total), the same clamp-instead-of-reject
    /// approach as <see cref="SessionService.ClampHistoryDays"/>.</summary>
    public static int Clamp(int limit) => Math.Max(0, limit);

    /// <summary>Applies an optional limit to an in-memory list (a search result).</summary>
    public static ListPage<T> Apply<T>(List<T> items, int? limit) =>
        limit is { } l ? new(items.Take(Clamp(l)).ToList(), items.Count) : new(items, items.Count);

    /// <summary>The controller half: writes the total header when the request asked for a limit
    /// and hands back the items, so the action keeps its declared return type (part of the
    /// committed OpenAPI contract, see <see cref="ServiceResultExtensions"/>).</summary>
    public static List<T> ToItems<T>(this ListPage<T> page, ControllerBase controller, int? limit)
    {
        if (limit.HasValue)
            controller.Response.Headers[TotalCountHeader] = page.Total.ToString(CultureInfo.InvariantCulture);
        return page.Items;
    }
}
