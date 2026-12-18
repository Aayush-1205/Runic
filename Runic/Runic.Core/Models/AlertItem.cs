namespace Runic.Core.Models;

public enum AlertPriority
{
    Low = 0,
    Normal = 1,
    High = 2,
    Critical = 3,
}

public sealed record AlertItem(
    Guid Id,
    string SourceId,
    string Title,
    string? Subtitle,
    AlertPriority Priority,
    DateTimeOffset EnqueuedAt,
    TimeSpan? Duration = null,
    string? ReplaceKey = null,
    bool IsSticky = false)
{
    public DateTimeOffset? ExpiresAt => Duration.HasValue ? EnqueuedAt + Duration.Value : null;

    public bool IsExpired(DateTimeOffset utcNow) =>
        !IsSticky && ExpiresAt.HasValue && utcNow >= ExpiresAt.Value;
}
