// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using Microsoft.EntityFrameworkCore;
using StudyLife.Server.Data;
using StudyLife.Shared;

namespace StudyLife.Server.Services;

/// <summary>
/// The /api/notes domain operations: listing, provider-dependent full-text search (see
/// <see cref="INoteSearchStrategy"/>) and the create/update/delete write paths with their
/// CourseId/SessionId resolution and note webhook events. <see cref="NotesController"/> keeps
/// only route binding and status-code mapping.
/// </summary>
public interface INoteService
{
    /// <summary>The notes, most recently updated first. <paramref name="limit"/> (null = all) keeps the
    /// first ones and the page's total still counts every note; <paramref name="withContent"/> false
    /// leaves each note's <c>Content</c> empty, so a caller that reads titles or counts does not
    /// load every note's full text.</summary>
    Task<ListPage<NoteDto>> ListAsync(int? limit = null, bool withContent = true);

    /// <summary>Full-text search over title + content, best match first; an empty query yields an
    /// empty page without touching the search index at all. <paramref name="limit"/> and
    /// <paramref name="withContent"/> as in <see cref="ListAsync"/>; the total counts every hit.</summary>
    Task<ListPage<NoteDto>> SearchAsync(string? query, int? limit = null, bool withContent = true);

    Task<ServiceResult<NoteDto>> CreateAsync(NoteDto dto);
    Task<ServiceResult<NoteDto>> UpdateAsync(int id, NoteDto dto);
    Task<ServiceResult> DeleteAsync(int id);
}

public class NoteService(
    StudyLifeDb db,
    INoteSearchStrategy searchStrategy,
    ICourseResolver courseResolver,
    WebhooksProxyClient webhooks,
    ICurrentUserAccessor currentUser) : INoteService
{
    public async Task<ListPage<NoteDto>> ListAsync(int? limit = null, bool withContent = true)
    {
        IQueryable<NoteEntity> ordered = db.Notes.AsNoTracking().OrderByDescending(n => n.UpdatedAt);
        if (limit is not { } l)
            return ListLimit.Apply(await ordered.Select(n => ToListDto(n, withContent)).ToListAsync(), null);

        // The count runs in SQL and only the kept rows are loaded: GET /api/notes?limit=0 is how a
        // caller asks for the number of notes without receiving any of them.
        var total = await db.Notes.CountAsync();
        var items = await ordered.Take(ListLimit.Clamp(l)).Select(n => ToListDto(n, withContent)).ToListAsync();
        return new ListPage<NoteDto>(items, total);
    }

    public async Task<ListPage<NoteDto>> SearchAsync(string? query, int? limit = null, bool withContent = true)
    {
        if (string.IsNullOrWhiteSpace(query)) return new ListPage<NoteDto>([], 0);

        // The provider strategies return the ranked hits as entities; the limit trims only what
        // goes over the wire, so the total is the number of hits.
        var notes = await searchStrategy.SearchAsync(db, query);
        return ListLimit.Apply(notes.Select(n => ToListDto(n, withContent)).ToList(), limit);
    }

    public async Task<ServiceResult<NoteDto>> CreateAsync(NoteDto dto)
    {
        // SourceUrl is rendered as a clickable link, and capture/MCP/API keys can set it - so
        // only an absolute http(s) URL is accepted (javascript:, data:, app schemes refused).
        if (dto.SourceUrl is not null && !WebLinkPolicy.IsWebLink(dto.SourceUrl))
            return ServiceResult<NoteDto>.Invalid(NoteValidationMessages.SourceUrlNotWebLink);
        // A note without a course is legit (e.g. a fresh capture before the AI enrichment or the
        // user assigns one) - only a NON-NULL CourseId/SessionId is validated, same "set means
        // checked" contract as the CourseId re-validation on UpdateAsync below.
        if (dto.CourseId is { } courseId)
        {
            var resolved = await courseResolver.ResolveForNewLinkAsync(courseId);
            if (resolved.Outcome != ServiceOutcome.Success) return ServiceResult<NoteDto>.Invalid(resolved.Error!);
        }
        if (dto.SessionId is { } sessionId)
        {
            var sessionExists = await db.Sessions.AnyAsync(s => s.Id == sessionId);
            if (!sessionExists) return ServiceResult<NoteDto>.Invalid(SessionValidationMessages.UnknownSessionId(sessionId));
        }

        var entity = new NoteEntity
        {
            Title = dto.Title,
            Content = dto.Content,
            CourseId = dto.CourseId,
            SessionId = dto.SessionId,
            IsMarkdown = dto.IsMarkdown,
            SourceUrl = dto.SourceUrl,
            CreatedAt = DateTime.Now,
            UpdatedAt = DateTime.Now
        };
        db.Notes.Add(entity);
        await db.SaveChangesAsync();
        _ = webhooks.PublishEventAsync(currentUser.AuthUserId, WebhookEventTypes.NoteCreated,
            new { noteId = entity.Id, courseId = entity.CourseId, sessionId = entity.SessionId }, CancellationToken.None);
        return ServiceResult<NoteDto>.Success(ToDto(entity));
    }

    public async Task<ServiceResult<NoteDto>> UpdateAsync(int id, NoteDto dto)
    {
        var entity = await db.Notes.FindAsync(id);
        if (entity == null) return ServiceResult<NoteDto>.NotFound();

        // Frozen-at-creation exemption, mirroring SessionService.UpdateAsync's CourseId handling
        // (audit finding M2 follow-up): only a CourseId/SessionId that actually CHANGED to a new
        // non-null value is re-validated - editing an old note still bound to a since-deleted
        // custom course (or a session that has since been removed) must keep working. Changing
        // TO null (detaching) never needs validation either way.
        if (dto.CourseId != entity.CourseId && dto.CourseId is { } courseId)
        {
            var resolved = await courseResolver.ResolveForNewLinkAsync(courseId);
            if (resolved.Outcome != ServiceOutcome.Success) return ServiceResult<NoteDto>.Invalid(resolved.Error!);
        }
        if (dto.SessionId != entity.SessionId && dto.SessionId is { } sessionId)
        {
            var sessionExists = await db.Sessions.AnyAsync(s => s.Id == sessionId);
            if (!sessionExists) return ServiceResult<NoteDto>.Invalid(SessionValidationMessages.UnknownSessionId(sessionId));
        }

        entity.Title = dto.Title;
        entity.Content = dto.Content;
        entity.CourseId = dto.CourseId;
        entity.SessionId = dto.SessionId;
        entity.IsMarkdown = dto.IsMarkdown;
        entity.UpdatedAt = DateTime.Now;
        await db.SaveChangesAsync();
        _ = webhooks.PublishEventAsync(currentUser.AuthUserId, WebhookEventTypes.NoteUpdated,
            new { noteId = entity.Id, courseId = entity.CourseId, sessionId = entity.SessionId }, CancellationToken.None);
        return ServiceResult<NoteDto>.Success(ToDto(entity));
    }

    public async Task<ServiceResult> DeleteAsync(int id)
    {
        var entity = await db.Notes.FindAsync(id);
        if (entity == null) return ServiceResult.NotFound();
        db.Notes.Remove(entity);
        await db.SaveChangesAsync();
        _ = webhooks.PublishEventAsync(currentUser.AuthUserId, WebhookEventTypes.NoteDeleted,
            new { noteId = entity.Id }, CancellationToken.None);
        return ServiceResult.Success();
    }

    // internal instead of private: reused by BackupController (JSON export) and the summary
    // endpoints (Dashboard/Stats/Wrapped), so none of them has to duplicate the same mapping.
    internal static NoteDto ToDto(NoteEntity e) => new()
    {
        Id = e.Id,
        Title = e.Title,
        Content = e.Content,
        CreatedAt = e.CreatedAt,
        UpdatedAt = e.UpdatedAt,
        CourseId = e.CourseId,
        SessionId = e.SessionId,
        IsMarkdown = e.IsMarkdown,
        SourceUrl = e.SourceUrl,
        Tags = e.Tags,
        Summary = e.Summary,
        RelatedNoteIds = CommaSeparatedIds.Parse(e.RelatedNoteIds)
    };

    /// <summary><see cref="ToDto(NoteEntity)"/>, with <c>Content</c> left empty unless
    /// <paramref name="withContent"/> - the light list form of <c>?content=false</c>.</summary>
    private static NoteDto ToListDto(NoteEntity e, bool withContent)
    {
        var dto = ToDto(e);
        if (!withContent) dto.Content = "";
        return dto;
    }
}

/// <summary>Stable, user-facing error text for a note write that fails validation - the note
/// analogue of <see cref="CourseValidationMessages"/>.</summary>
public static class NoteValidationMessages
{
    public const string SourceUrlNotWebLink = "SourceUrl must be an absolute http or https URL.";
}
