using System.Security.Claims;
using Bookollab.Api.Domain.Communities;
using Bookollab.Api.Domain.Moderation;
using Bookollab.Api.Domain.Notifications;
using Bookollab.Api.Features.Common;
using Bookollab.Api.Features.Communities;
using Bookollab.Api.Features.Notifications;
using Bookollab.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Bookollab.Api.Features.Moderation;

public sealed record CreateReportRequest(ReportTargetKind TargetKind, Guid TargetId, string Reason);
public sealed record ResolveReportRequest(bool Dismiss, string? Note, bool RemoveContent, int? MuteMinutes, bool Ban);
public sealed record MuteRequest(int Minutes, string? Reason);
public sealed record BanRequest(string? Reason);
public sealed record RatingRequest(ContentRating Rating);

public sealed record ReportDto(
    Guid Id, ReportTargetKind TargetKind, Guid TargetId, string? TargetLabel, string Reason, ReportStatus Status,
    Guid ReporterUserId, string ReporterName, Guid? TargetUserId, string? TargetUserName, DateTimeOffset CreatedAt,
    string? HandledByName, DateTimeOffset? HandledAt, string? Resolution);

public sealed record SanctionedMemberDto(Guid UserId, string UserName, string DisplayName, string? AvatarKey, string? Reason, DateTimeOffset? Until, DateTimeOffset? Since);
public sealed record SanctionsDto(List<SanctionedMemberDto> Muted, List<SanctionedMemberDto> Banned);
public sealed record ModerationEntryDto(Guid Id, ModerationActionKind Kind, string ActorName, string? TargetName, string? Reason, DateTimeOffset? ExpiresAt, DateTimeOffset CreatedAt);

public static class ModerationEndpoints
{
    private const int MaxMuteMinutes = 60 * 24 * 365;

    public static void MapModerationEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/communities/{slug}").WithTags("Moderation").RequireAuthorization();
        g.MapPost("/reports", CreateReport).WithName("CreateReport").Produces(StatusCodes.Status204NoContent);
        g.MapGet("/reports", ListReports).WithName("ListReports").Produces<List<ReportDto>>();
        g.MapPost("/reports/{id:guid}/resolve", ResolveReport).WithName("ResolveReport").Produces(StatusCodes.Status204NoContent);
        g.MapGet("/moderation/sanctions", Sanctions).WithName("ListSanctions").Produces<SanctionsDto>();
        g.MapGet("/moderation/log", Log).WithName("ModerationLog").Produces<List<ModerationEntryDto>>();
        g.MapPost("/members/{userId:guid}/mute", Mute).WithName("MuteMember").Produces(StatusCodes.Status204NoContent);
        g.MapPost("/members/{userId:guid}/unmute", Unmute).WithName("UnmuteMember").Produces(StatusCodes.Status204NoContent);
        g.MapPost("/members/{userId:guid}/ban", Ban).WithName("BanMember").Produces(StatusCodes.Status204NoContent);
        g.MapPost("/bans/{userId:guid}/remove", Unban).WithName("UnbanMember").Produces(StatusCodes.Status204NoContent);
        g.MapPut("/rating", SetRating).WithName("SetContentRating").Produces(StatusCodes.Status204NoContent);
    }

    // ------------------------------------------------------------------ reports

    private static async Task<IResult> CreateReport(string slug, CreateReportRequest req, ClaimsPrincipal user, AppDbContext db, PermissionService perms, NotificationService notifications, CancellationToken ct)
    {
        var (access, error) = await CommunityEndpoints.RequireMemberAsync(slug, user, perms, ct);
        if (error is not null) return error;
        var reason = req.Reason?.Trim() ?? "";
        if (reason.Length is < 3 or > 1000) return Problems.Validation("reason", "Explique o motivo da denúncia (3 a 1.000 caracteres).");
        var communityId = access!.Community.Id;
        var reporterId = user.UserId();

        var (targetUserId, label, found) = await ResolveTargetAsync(db, communityId, req.TargetKind, req.TargetId, ct);
        if (!found) return Problems.NotFound("O conteúdo denunciado não existe nesta comunidade.");
        if (targetUserId == reporterId) return Problems.Validation("targetId", "Você não pode denunciar o seu próprio conteúdo.");
        if (await db.Reports.AnyAsync(r => r.CommunityId == communityId && r.ReporterUserId == reporterId
                && r.TargetKind == req.TargetKind && r.TargetId == req.TargetId && r.Status == ReportStatus.Open, ct))
            return TypedResults.NoContent(); // already reported by this member and still open

        db.Reports.Add(new Report
        {
            CommunityId = communityId, ReporterUserId = reporterId, TargetKind = req.TargetKind, TargetId = req.TargetId,
            TargetUserId = targetUserId, TargetLabel = label, Reason = reason,
        });
        await db.SaveChangesAsync(ct);

        var moderators = await db.Memberships
            .Where(m => m.CommunityId == communityId && m.UserId != reporterId && (m.Role.Permissions & CommunityPermission.ModerateContent) != 0)
            .Select(m => m.UserId).ToListAsync(ct);
        await notifications.NotifyAsync(moderators, NotificationType.Moderation, "Nova denúncia na fila",
            label, $"/c/{slug}/moderacao", communityId, reporterId, ct);
        return TypedResults.NoContent();
    }

    private static async Task<(Guid? UserId, string? Label, bool Found)> ResolveTargetAsync(AppDbContext db, Guid communityId, ReportTargetKind kind, Guid id, CancellationToken ct)
    {
        switch (kind)
        {
            case ReportTargetKind.Chapter:
                var ch = await db.Chapters.Where(c => c.Id == id && c.CommunityId == communityId && c.DeletedAt == null)
                    .Select(c => new { c.AuthorUserId, c.Title }).SingleOrDefaultAsync(ct);
                return ch is null ? (null, null, false) : (ch.AuthorUserId, ch.Title, true);
            case ReportTargetKind.SceneAction:
                var ac = await db.SceneActions.Where(a => a.Id == id && a.DeletedAt == null)
                    .Join(db.Scenes.Where(s => s.CommunityId == communityId), a => a.SceneId, s => s.Id, (a, s) => new { a.AuthorUserId, a.Content, s.Title })
                    .SingleOrDefaultAsync(ct);
                return ac is null ? (null, null, false) : (ac.AuthorUserId, Short(ac.Content.Length > 0 ? ac.Content : "(imagem)") + " — " + ac.Title, true);
            case ReportTargetKind.Character:
                var cr = await db.Characters.Where(c => c.Id == id && c.CommunityId == communityId)
                    .Select(c => new { c.OwnerUserId, c.Name }).SingleOrDefaultAsync(ct);
                return cr is null ? (null, null, false) : (cr.OwnerUserId, cr.Name, true);
            case ReportTargetKind.Sheet:
                var sh = await db.EncyclopediaSheets.Where(s => s.Id == id && s.CommunityId == communityId)
                    .Select(s => new { s.OwnerUserId, s.Name }).SingleOrDefaultAsync(ct);
                return sh is null ? (null, null, false) : (sh.OwnerUserId, sh.Name, true);
            default: // Member: TargetId is the user id
                var m = await db.Memberships.Where(x => x.CommunityId == communityId && x.UserId == id)
                    .Select(x => new { x.UserId, Name = x.Nickname ?? x.User.DisplayName }).SingleOrDefaultAsync(ct);
                return m is null ? (null, null, false) : (m.UserId, m.Name, true);
        }
    }

    private static string Short(string text) => text.Length <= 80 ? text : text[..80] + "…";

    private static async Task<IResult> ListReports(string slug, ReportStatus? status, ClaimsPrincipal user, AppDbContext db, PermissionService perms, CancellationToken ct)
    {
        var (access, error) = await CommunityEndpoints.RequireAsync(slug, CommunityPermission.ModerateContent, user, perms, ct);
        if (error is not null) return error;
        var query = db.Reports.Where(r => r.CommunityId == access!.Community.Id);
        query = status is { } s ? query.Where(r => r.Status == s) : query;
        var rows = await query
            .OrderBy(r => r.Status).ThenByDescending(r => r.CreatedAt).Take(200)
            .Select(r => new
            {
                r.Id, r.TargetKind, r.TargetId, r.TargetLabel, r.Reason, r.Status, r.ReporterUserId, r.TargetUserId, r.CreatedAt, r.HandledByUserId, r.HandledAt, r.Resolution,
            }).ToListAsync(ct);
        var ids = rows.SelectMany(r => new[] { r.ReporterUserId, r.TargetUserId ?? Guid.Empty, r.HandledByUserId ?? Guid.Empty }).Distinct().ToList();
        var names = await db.Users.Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        string? Name(Guid? id) => id is { } g && names.TryGetValue(g, out var n) ? n : null;
        return TypedResults.Ok(rows.Select(r => new ReportDto(
            r.Id, r.TargetKind, r.TargetId, r.TargetLabel, r.Reason, r.Status, r.ReporterUserId, Name(r.ReporterUserId) ?? "—",
            r.TargetUserId, Name(r.TargetUserId), r.CreatedAt, Name(r.HandledByUserId), r.HandledAt, r.Resolution)).ToList());
    }

    private static async Task<IResult> ResolveReport(string slug, Guid id, ResolveReportRequest req, ClaimsPrincipal user, AppDbContext db, PermissionService perms, NotificationService notifications, TimeProvider clock, CancellationToken ct)
    {
        var (access, error) = await CommunityEndpoints.RequireAsync(slug, CommunityPermission.ModerateContent, user, perms, ct);
        if (error is not null) return error;
        var communityId = access!.Community.Id;
        var report = await db.Reports.SingleOrDefaultAsync(r => r.Id == id && r.CommunityId == communityId && r.Status == ReportStatus.Open, ct);
        if (report is null) return Problems.NotFound("Denúncia não encontrada ou já analisada.");
        var actorId = user.UserId();
        var now = clock.GetUtcNow();
        var note = string.IsNullOrWhiteSpace(req.Note) ? null : req.Note.Trim();
        if (note?.Length > 1000) return Problems.Validation("note", "A nota pode ter até 1.000 caracteres.");

        if (!req.Dismiss)
        {
            if (req.RemoveContent)
            {
                if (report.TargetKind == ReportTargetKind.SceneAction)
                {
                    var action = await db.SceneActions.SingleOrDefaultAsync(a => a.Id == report.TargetId, ct);
                    if (action is { DeletedAt: null }) action.DeletedAt = now;
                }
                else if (report.TargetKind == ReportTargetKind.Chapter)
                {
                    var chapter = await db.Chapters.SingleOrDefaultAsync(c => c.Id == report.TargetId, ct);
                    if (chapter is { DeletedAt: null }) chapter.DeletedAt = now;
                }
                else return Problems.Validation("removeContent", "Este tipo de conteúdo não pode ser removido pela denúncia.");
                db.ModerationEntries.Add(new ModerationEntry { CommunityId = communityId, ActorUserId = actorId, TargetUserId = report.TargetUserId, Kind = ModerationActionKind.ContentRemoved, Reason = note ?? report.TargetLabel, ReportId = report.Id });
            }
            if (report.TargetUserId is { } offender && (req.MuteMinutes is > 0 || req.Ban))
            {
                var guard = await GuardTargetAsync(db, access, offender, ct);
                if (guard is not null) return guard;
                if (req.Ban) await ApplyBanAsync(db, access, offender, actorId, note, ct);
                else await ApplyMuteAsync(db, access, offender, actorId, req.MuteMinutes!.Value, note, now, ct);
            }
        }

        report.Status = req.Dismiss ? ReportStatus.Dismissed : ReportStatus.Resolved;
        report.HandledByUserId = actorId;
        report.HandledAt = now;
        report.Resolution = note;
        db.ModerationEntries.Add(new ModerationEntry
        {
            CommunityId = communityId, ActorUserId = actorId, TargetUserId = report.TargetUserId,
            Kind = req.Dismiss ? ModerationActionKind.ReportDismissed : ModerationActionKind.ReportResolved, Reason = note ?? report.Reason, ReportId = report.Id,
        });
        await db.SaveChangesAsync(ct);
        await notifications.NotifyAsync(report.ReporterUserId, NotificationType.Moderation, "Sua denúncia foi analisada",
            req.Dismiss ? "A moderação não encontrou motivo para agir." : "A moderação tomou providências.", null, communityId, actorId, ct);
        return TypedResults.NoContent();
    }

    // ------------------------------------------------------------------ sanctions

    /// <summary>Only someone ranked above the target can sanction them; nobody sanctions the Owner or themselves.</summary>
    private static async Task<IResult?> GuardTargetAsync(AppDbContext db, MemberAccess actor, Guid targetUserId, CancellationToken ct)
    {
        if (targetUserId == actor.Membership.UserId) return Problems.Forbidden("Você não pode aplicar isso a si mesmo.");
        var target = await db.Memberships.Include(m => m.Role)
            .SingleOrDefaultAsync(m => m.CommunityId == actor.Community.Id && m.UserId == targetUserId, ct);
        if (target is null) return Problems.NotFound("Membro não encontrado.");
        if (target.Role.BaseKind == BaseRoleKind.Owner) return Problems.Forbidden("O Dono não pode ser punido.");
        if (target.Role.Position <= actor.Role.Position) return Problems.Forbidden("Você só pode agir sobre membros com cargo abaixo do seu.");
        return null;
    }

    private static async Task ApplyMuteAsync(AppDbContext db, MemberAccess actor, Guid targetUserId, Guid actorId, int minutes, string? reason, DateTimeOffset now, CancellationToken ct)
    {
        var membership = await db.Memberships.SingleAsync(m => m.CommunityId == actor.Community.Id && m.UserId == targetUserId, ct);
        membership.MutedUntil = now.AddMinutes(Math.Clamp(minutes, 1, MaxMuteMinutes));
        membership.MuteReason = reason;
        db.ModerationEntries.Add(new ModerationEntry { CommunityId = actor.Community.Id, ActorUserId = actorId, TargetUserId = targetUserId, Kind = ModerationActionKind.Mute, Reason = reason, ExpiresAt = membership.MutedUntil });
    }

    private static async Task ApplyBanAsync(AppDbContext db, MemberAccess actor, Guid targetUserId, Guid actorId, string? reason, CancellationToken ct)
    {
        var membership = await db.Memberships.SingleOrDefaultAsync(m => m.CommunityId == actor.Community.Id && m.UserId == targetUserId, ct);
        if (membership is not null) db.Memberships.Remove(membership);
        if (!await db.CommunityBans.AnyAsync(b => b.CommunityId == actor.Community.Id && b.UserId == targetUserId, ct))
            db.CommunityBans.Add(new CommunityBan { CommunityId = actor.Community.Id, UserId = targetUserId, BannedByUserId = actorId, Reason = reason });
        db.ModerationEntries.Add(new ModerationEntry { CommunityId = actor.Community.Id, ActorUserId = actorId, TargetUserId = targetUserId, Kind = ModerationActionKind.Ban, Reason = reason });
    }

    private static async Task<IResult> Mute(string slug, Guid userId, MuteRequest req, ClaimsPrincipal user, AppDbContext db, PermissionService perms, NotificationService notifications, TimeProvider clock, CancellationToken ct)
    {
        var (access, error) = await CommunityEndpoints.RequireAsync(slug, CommunityPermission.ModerateMembers, user, perms, ct);
        if (error is not null) return error;
        if (req.Minutes is < 1 or > MaxMuteMinutes) return Problems.Validation("minutes", "Escolha uma duração entre 1 minuto e 1 ano.");
        var reason = string.IsNullOrWhiteSpace(req.Reason) ? null : req.Reason.Trim();
        if (reason?.Length > 1000) return Problems.Validation("reason", "O motivo pode ter até 1.000 caracteres.");
        var guard = await GuardTargetAsync(db, access!, userId, ct);
        if (guard is not null) return guard;
        await ApplyMuteAsync(db, access!, userId, user.UserId(), req.Minutes, reason, clock.GetUtcNow(), ct);
        await db.SaveChangesAsync(ct);
        await notifications.NotifyAsync(userId, NotificationType.Moderation, $"Você foi silenciado em \"{access!.Community.Name}\"",
            reason, null, access.Community.Id, user.UserId(), ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> Unmute(string slug, Guid userId, ClaimsPrincipal user, AppDbContext db, PermissionService perms, CancellationToken ct)
    {
        var (access, error) = await CommunityEndpoints.RequireAsync(slug, CommunityPermission.ModerateMembers, user, perms, ct);
        if (error is not null) return error;
        var membership = await db.Memberships.SingleOrDefaultAsync(m => m.CommunityId == access!.Community.Id && m.UserId == userId, ct);
        if (membership is null) return Problems.NotFound("Membro não encontrado.");
        membership.MutedUntil = null;
        membership.MuteReason = null;
        db.ModerationEntries.Add(new ModerationEntry { CommunityId = access!.Community.Id, ActorUserId = user.UserId(), TargetUserId = userId, Kind = ModerationActionKind.Unmute });
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> Ban(string slug, Guid userId, BanRequest req, ClaimsPrincipal user, AppDbContext db, PermissionService perms, NotificationService notifications, CancellationToken ct)
    {
        var (access, error) = await CommunityEndpoints.RequireAsync(slug, CommunityPermission.ModerateMembers, user, perms, ct);
        if (error is not null) return error;
        var reason = string.IsNullOrWhiteSpace(req.Reason) ? null : req.Reason.Trim();
        if (reason?.Length > 1000) return Problems.Validation("reason", "O motivo pode ter até 1.000 caracteres.");
        var guard = await GuardTargetAsync(db, access!, userId, ct);
        if (guard is not null) return guard;
        await ApplyBanAsync(db, access!, userId, user.UserId(), reason, ct);
        await db.SaveChangesAsync(ct);
        await notifications.NotifyAsync(userId, NotificationType.Moderation, $"Você foi banido de \"{access!.Community.Name}\"",
            reason, null, null, user.UserId(), ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> Unban(string slug, Guid userId, ClaimsPrincipal user, AppDbContext db, PermissionService perms, CancellationToken ct)
    {
        var (access, error) = await CommunityEndpoints.RequireAsync(slug, CommunityPermission.ModerateMembers, user, perms, ct);
        if (error is not null) return error;
        var ban = await db.CommunityBans.SingleOrDefaultAsync(b => b.CommunityId == access!.Community.Id && b.UserId == userId, ct);
        if (ban is null) return Problems.NotFound("Este usuário não está banido.");
        db.CommunityBans.Remove(ban);
        db.ModerationEntries.Add(new ModerationEntry { CommunityId = access!.Community.Id, ActorUserId = user.UserId(), TargetUserId = userId, Kind = ModerationActionKind.Unban });
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> Sanctions(string slug, ClaimsPrincipal user, AppDbContext db, PermissionService perms, TimeProvider clock, CancellationToken ct)
    {
        var (access, error) = await CommunityEndpoints.RequireAsync(slug, CommunityPermission.ModerateMembers, user, perms, ct);
        if (error is not null) return error;
        var communityId = access!.Community.Id;
        var now = clock.GetUtcNow();
        var muted = await db.Memberships
            .Where(m => m.CommunityId == communityId && m.MutedUntil != null && m.MutedUntil > now)
            .OrderBy(m => m.MutedUntil)
            .Select(m => new SanctionedMemberDto(m.UserId, m.User.UserName!, m.Nickname ?? m.User.DisplayName, m.AvatarKey ?? m.User.AvatarKey, m.MuteReason, m.MutedUntil, null))
            .ToListAsync(ct);
        var banned = await db.CommunityBans
            .Where(b => b.CommunityId == communityId)
            .Join(db.Users, b => b.UserId, u => u.Id, (b, u) => new SanctionedMemberDto(u.Id, u.UserName!, u.DisplayName, u.AvatarKey, b.Reason, null, b.CreatedAt))
            .ToListAsync(ct);
        return TypedResults.Ok(new SanctionsDto(muted, banned));
    }

    private static async Task<IResult> Log(string slug, ClaimsPrincipal user, AppDbContext db, PermissionService perms, CancellationToken ct)
    {
        var (access, error) = await CommunityEndpoints.RequireAsync(slug, CommunityPermission.ModerateMembers, user, perms, ct);
        if (error is not null) return error;
        var rows = await db.ModerationEntries
            .Where(e => e.CommunityId == access!.Community.Id)
            .OrderByDescending(e => e.CreatedAt).Take(200)
            .ToListAsync(ct);
        var ids = rows.SelectMany(r => new[] { r.ActorUserId, r.TargetUserId ?? Guid.Empty }).Distinct().ToList();
        var names = await db.Users.Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        string? Name(Guid? id) => id is { } g && names.TryGetValue(g, out var n) ? n : null;
        return TypedResults.Ok(rows.Select(e => new ModerationEntryDto(e.Id, e.Kind, Name(e.ActorUserId) ?? "—", Name(e.TargetUserId), e.Reason, e.ExpiresAt, e.CreatedAt)).ToList());
    }

    // ------------------------------------------------------------------ content rating

    private static async Task<IResult> SetRating(string slug, RatingRequest req, ClaimsPrincipal user, AppDbContext db, PermissionService perms, CancellationToken ct)
    {
        var (access, error) = await CommunityEndpoints.RequireAsync(slug, CommunityPermission.ManageCommunity, user, perms, ct);
        if (error is not null) return error;
        if (!Enum.IsDefined(req.Rating)) return Problems.Validation("rating", "Classificação inválida.");
        if (access!.Community.ContentRating == req.Rating) return TypedResults.NoContent();
        db.ModerationEntries.Add(new ModerationEntry
        {
            CommunityId = access.Community.Id, ActorUserId = user.UserId(), Kind = ModerationActionKind.RatingChanged,
            Reason = $"{access.Community.ContentRating} → {req.Rating}",
        });
        access.Community.ContentRating = req.Rating;
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }
}
