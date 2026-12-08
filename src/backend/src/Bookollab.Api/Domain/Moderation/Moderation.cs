namespace Bookollab.Api.Domain.Moderation;

public enum ReportTargetKind
{
    Chapter,
    SceneAction,
    Character,
    Sheet,
    Member,
}

public enum ReportStatus
{
    Open,
    Resolved,
    Dismissed,
}

/// <summary>A member's report of a piece of content (or of a member) to the community's moderation.</summary>
public sealed class Report
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid CommunityId { get; set; }
    public Guid ReporterUserId { get; set; }
    public ReportTargetKind TargetKind { get; set; }
    public Guid TargetId { get; set; }

    /// <summary>The member responsible for the reported content (resolved when the report is created).</summary>
    public Guid? TargetUserId { get; set; }

    /// <summary>Short label of the target at report time, so the queue still reads well if the content changes.</summary>
    public string? TargetLabel { get; set; }
    public required string Reason { get; set; }
    public ReportStatus Status { get; set; } = ReportStatus.Open;
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public Guid? HandledByUserId { get; set; }
    public DateTimeOffset? HandledAt { get; set; }
    public string? Resolution { get; set; }
}

public enum ModerationActionKind
{
    Mute,
    Unmute,
    Kick,
    Ban,
    Unban,
    ReportResolved,
    ReportDismissed,
    ContentRemoved,
    RatingChanged,
}

/// <summary>Moderation log: who did what, to whom, when and why.</summary>
public sealed class ModerationEntry
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid CommunityId { get; set; }
    public Guid ActorUserId { get; set; }
    public Guid? TargetUserId { get; set; }
    public ModerationActionKind Kind { get; set; }
    public string? Reason { get; set; }

    /// <summary>For mutes: when the member can post again.</summary>
    public DateTimeOffset? ExpiresAt { get; set; }
    public Guid? ReportId { get; set; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>A user barred from a community (cannot join again until unbanned).</summary>
public sealed class CommunityBan
{
    public Guid CommunityId { get; set; }
    public Guid UserId { get; set; }
    public Guid BannedByUserId { get; set; }
    public string? Reason { get; set; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
}
