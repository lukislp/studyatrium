// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

namespace StudyLife.Server.Services;

/// <summary>
/// Old course id -> new course id, the one remapping both id-moving operations share: the JSON
/// backup import (the file's course ids onto the rows it creates) and the upgrade of the former
/// built-in programme (ids 1-62 onto the user's own copy, BuiltInProgrammeUpgrade). Ids are public
/// course ids (CourseDto.Id) on both sides. An id the map does not know is dangling: the caller
/// decides whether that drops the reference (import) or is an error (upgrade).
/// </summary>
public sealed class CourseIdMap
{
    private readonly Dictionary<int, int> _map = new();

    public void Add(int oldId, int newId) => _map[oldId] = newId;

    public void AddRange(IReadOnlyDictionary<int, int> pairs)
    {
        foreach (var (oldId, newId) in pairs) Add(oldId, newId);
    }

    /// <summary>The new id of <paramref name="oldId"/>, or null when the map does not know it.</summary>
    public int? Map(int oldId) => _map.TryGetValue(oldId, out var newId) ? newId : null;

    /// <summary>Every mapped pair, old id first.</summary>
    public IReadOnlyDictionary<int, int> Pairs => _map;

    public int Count => _map.Count;

    /// <summary>
    /// Maps a list of ids (the settings' selected/completed course lists), keeping the order and
    /// dropping duplicates the mapping creates. Ids the map does not know are passed through when
    /// <paramref name="keepUnknown"/> is true and dropped (reported to <paramref name="onDropped"/>)
    /// otherwise.
    /// </summary>
    public List<int> MapList(IEnumerable<int> ids, bool keepUnknown, Action<int>? onDropped = null)
    {
        var result = new List<int>();
        foreach (var id in ids)
        {
            var mapped = Map(id);
            if (mapped is null && !keepUnknown) { onDropped?.Invoke(id); continue; }
            var value = mapped ?? id;
            if (!result.Contains(value)) result.Add(value);
        }
        return result;
    }
}
