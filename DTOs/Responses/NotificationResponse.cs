namespace WebsiteQuanLyThuVien.DTOs.Responses;

public class PublicAnnouncementItemResponse
{
    public Guid Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public string MessagePreview { get; set; } = string.Empty;
    public string NotificationType { get; set; } = string.Empty;
    public string NotificationTypeLabel { get; set; } = string.Empty;
    public string? ActionUrl { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class UserNotificationItemResponse
{
    public Guid Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public string MessagePreview { get; set; } = string.Empty;
    public string NotificationType { get; set; } = string.Empty;
    public string NotificationTypeLabel { get; set; } = string.Empty;
    public string? ActionUrl { get; set; }
    public bool IsRead { get; set; }
    public DateTime? ReadAt { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class BroadcastResultResponse
{
    public Guid NotificationId { get; set; }
    public int RecipientCount { get; set; }
    public bool EmailQueued { get; set; }
    public string Message { get; set; } = string.Empty;
}