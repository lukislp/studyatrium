// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using Microsoft.EntityFrameworkCore;
using StudyLife.Server.Data;
using StudyLife.Shared;

namespace StudyLife.Server.Services;

/// <summary>
/// The programme a request is scoped to: its course catalog and ECTS group quotas. Every
/// server-side aggregate (MetricsController for Home Assistant/MCP, the dashboard summary for
/// the web client, the background jobs) must filter sessions and goals through exactly this
/// course-id set, the same way the client pages do with AppStateService.GetCoursesAsync - one
/// resolver instead of a copy per caller keeps those sets from drifting apart.
/// </summary>
public sealed record ProgrammeScope(
    int? ProgramId,
    string Name,
    List<CourseDto> Catalog,
    IReadOnlyDictionary<string, int> GroupQuotas)
{
    /// <summary>No programme: the user has none active (a new user, or one who deleted their last
    /// programme). Every course list, and with it every scoped aggregate, is empty.</summary>
    public static ProgrammeScope None => new(null, "", new List<CourseDto>(), new Dictionary<string, int>());

    /// <summary>Course ids of this programme - the filter every scoped query applies.</summary>
    public HashSet<int> CourseIds => Catalog.Select(c => c.Id).ToHashSet();
}

public interface IProgrammeScopeResolver
{
    /// <summary>
    /// Resolves the programme to scope to. <paramref name="programParam"/> is the optional
    /// request override (0 = no programme, null = "use the active one"); when it is absent the
    /// user's <paramref name="activeStudyProgramId"/> decides - no active programme, or one that no
    /// longer exists, is <see cref="ProgrammeScope.None"/>. Returns null only when an explicitly
    /// requested programme does not exist (the caller answers 404).
    /// </summary>
    Task<ProgrammeScope?> ResolveAsync(int? programParam, int? activeStudyProgramId);
}

public sealed class ProgrammeScopeResolver : IProgrammeScopeResolver
{
    private readonly StudyLifeDb _db;

    public ProgrammeScopeResolver(StudyLifeDb db) => _db = db;

    public async Task<ProgrammeScope?> ResolveAsync(int? programParam, int? activeStudyProgramId)
    {
        if (programParam is 0) return ProgrammeScope.None;
        var programId = programParam ?? activeStudyProgramId;
        if (programId is null) return ProgrammeScope.None;

        var program = await _db.StudyPrograms.AsNoTracking().FirstOrDefaultAsync(p => p.Id == programId.Value);
        if (program == null) return programParam.HasValue ? null : ProgrammeScope.None;
        var catalog = await StudyProgramCatalog.LoadCoursesAsync(_db, program.Id);
        var groupQuotas = await StudyProgramCatalog.LoadGroupQuotasAsync(_db, program.Id);
        return new ProgrammeScope(program.Id, program.Name, catalog, groupQuotas);
    }
}
