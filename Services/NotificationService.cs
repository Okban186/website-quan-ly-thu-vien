using Microsoft.EntityFrameworkCore;
using WebsiteQuanLyThuVien.Common;
using WebsiteQuanLyThuVien.Data;
using WebsiteQuanLyThuVien.DTOs;
using WebsiteQuanLyThuVien.DTOs.Requests;
using WebsiteQuanLyThuVien.DTOs.Responses;
using WebsiteQuanLyThuVien.Enums;
using WebsiteQuanLyThuVien.Exceptions;
using WebsiteQuanLyThuVien.Models;
using WebsiteQuanLyThuVien.Services.Notifications;

namespace WebsiteQuanLyThuVien.Services;

public class NotificationService : INotificationService
{
    private readonly ApplicationDbContext _context;
    private readonly INotificationEmailQueue _emailQueue;

    public NotificationService(
        ApplicationDbContext context,
        INotificationEmailQueue emailQueue)
    {
        _context = context;
        _emailQueue = emailQueue;
    }

    public async Task<BroadcastResultResponse> SendBroadcastAsync(
        CreateBroadcastNotificationRequest request,
        CancellationToken cancellationToken = default)
    {
        var title = request.Title?.Trim() ?? string.Empty;
        var message = request.Message?.Trim() ?? string.Empty;

        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(message))
        {
            throw new BusinessException("Tiêu đề và nội dung thông báo không được để trống.");
        }

        var normalizedActionUrl = NormalizeAndValidateActionUrl(request.ActionUrl);
        var nowUtc = DateTime.UtcNow;
        var notificationId = Guid.NewGuid();

        var notification = new Notification
        {
            Id = notificationId,
            Title = title,
            Message = message,
            NotificationType = NotificationTypes.Broadcast,
            ActionUrl = normalizedActionUrl,
            CreatedAt = nowUtc
        };

        int recipientCount;
        await using (var dbTx = await _context.Database.BeginTransactionAsync(cancellationToken))
        {
            _context.Notifications.Add(notification);
            await _context.SaveChangesAsync(cancellationToken);

            var activeStatus = nameof(UserStatus.ACTIVE);
            recipientCount = await _context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO notification_recipients (notification_id, user_id, is_read, read_at)
                SELECT {notificationId}, id, CAST(0 AS bit), NULL
                FROM users
                WHERE status = {activeStatus}
                """, cancellationToken);

            await dbTx.CommitAsync(cancellationToken);
        }

        if (request.SendEmail && recipientCount > 0)
        {
            await _emailQueue.EnqueueAsync(
                new NotificationEmailJob(notificationId, title, message, normalizedActionUrl),
                cancellationToken);
        }

        return new BroadcastResultResponse
        {
            NotificationId = notificationId,
            RecipientCount = recipientCount,
            EmailQueued = request.SendEmail && recipientCount > 0,
            Message = request.SendEmail && recipientCount > 0
                ? $"Đã đăng thông báo tổng tới {recipientCount} tài khoản và đưa vào hàng đợi gửi Email."
                : $"Đã đăng thông báo tổng trên web tới {recipientCount} tài khoản."
        };
    }

    public async Task<Guid> SendToUsersAsync(
        IReadOnlyList<Guid> userIds,
        string title,
        string message,
        string notificationType,
        string? actionUrl = null,
        bool sendEmail = false,
        CancellationToken cancellationToken = default)
    {
        if (userIds is null || userIds.Count == 0) return Guid.Empty;

        var trimmedTitle = title?.Trim() ?? string.Empty;
        var trimmedMessage = message?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedTitle) || string.IsNullOrWhiteSpace(trimmedMessage))
        {
            throw new BusinessException("Tiêu đề và nội dung thông báo không được để trống.");
        }

        var normalizedActionUrl = NormalizeAndValidateActionUrl(actionUrl);
        var distinctIds = userIds.Distinct().ToList();

        var validUserIds = await _context.Users
            .AsNoTracking()
            .Where(u => distinctIds.Contains(u.Id) && u.Status == UserStatus.ACTIVE)
            .Select(u => u.Id)
            .ToListAsync(cancellationToken);

        if (validUserIds.Count == 0) return Guid.Empty;

        var notificationId = Guid.NewGuid();
        var notification = new Notification
        {
            Id = notificationId,
            Title = trimmedTitle,
            Message = trimmedMessage,
            NotificationType = string.IsNullOrWhiteSpace(notificationType)
                ? NotificationTypes.System
                : notificationType.Trim().ToUpperInvariant(),
            ActionUrl = normalizedActionUrl,
            CreatedAt = DateTime.UtcNow
        };

        await using (var dbTx = await _context.Database.BeginTransactionAsync(cancellationToken))
        {
            _context.Notifications.Add(notification);

            var recipients = validUserIds.Select(uid => new NotificationRecipient
            {
                NotificationId = notificationId,
                UserId = uid,
                IsRead = false,
                ReadAt = null
            });

            _context.NotificationRecipients.AddRange(recipients);
            await _context.SaveChangesAsync(cancellationToken);
            await dbTx.CommitAsync(cancellationToken);
        }

        if (sendEmail)
        {
            await _emailQueue.EnqueueAsync(
                new NotificationEmailJob(notificationId, notification.Title, notification.Message, normalizedActionUrl),
                cancellationToken);
        }

        return notificationId;
    }

    public async Task<PagedResult<PublicAnnouncementItemResponse>> GetPublicAnnouncementsAsync(
        int page = 1,
        int pageSize = 4,
        CancellationToken cancellationToken = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 20);

        var query = _context.Notifications
            .AsNoTracking()
            .Where(n => n.NotificationType == NotificationTypes.Broadcast);

        var totalItems = await query.CountAsync(cancellationToken);
        var rawItems = await query
            .OrderByDescending(n => n.CreatedAt)
            .ThenByDescending(n => n.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(n => new
            {
                n.Id,
                n.Title,
                n.Message,
                n.NotificationType,
                n.ActionUrl,
                n.CreatedAt
            })
            .ToListAsync(cancellationToken);

        var items = rawItems.Select(n =>
        {
            var type = n.NotificationType ?? NotificationTypes.Broadcast;
            return new PublicAnnouncementItemResponse
            {
                Id = n.Id,
                Title = n.Title,
                Message = n.Message,
                MessagePreview = SafeMarkDownRerender.ToPlainText(n.Message),
                NotificationType = type,
                NotificationTypeLabel = NotificationTypeHelper.GetLabel(type),
                ActionUrl = n.ActionUrl,
                CreatedAt = DateTime.SpecifyKind(n.CreatedAt, DateTimeKind.Utc)
            };
        }).ToList();

        return new PagedResult<PublicAnnouncementItemResponse>
        {
            Items = items,
            Page = page,
            PageSize = pageSize,
            TotalItems = totalItems
        };
    }

    public async Task<PagedResult<UserNotificationItemResponse>> GetMyNotificationsAsync(
        Guid userId,
        int page = 1,
        int pageSize = 10,
        bool unreadOnly = false,
        CancellationToken cancellationToken = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 50);

        var query = _context.NotificationRecipients
            .AsNoTracking()
            .Where(nr => nr.UserId == userId);

        if (unreadOnly)
        {
            query = query.Where(nr => !nr.IsRead);
        }

        var totalItems = await query.CountAsync(cancellationToken);
        var rawItems = await query
            .OrderByDescending(nr => nr.Notification.CreatedAt)
            .ThenByDescending(nr => nr.NotificationId)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(nr => new
            {
                nr.NotificationId,
                nr.Notification.Title,
                nr.Notification.Message,
                nr.Notification.NotificationType,
                nr.Notification.ActionUrl,
                nr.IsRead,
                nr.ReadAt,
                nr.Notification.CreatedAt
            })
            .ToListAsync(cancellationToken);

        var items = rawItems.Select(nr =>
        {
            var type = nr.NotificationType ?? NotificationTypes.System;
            return new UserNotificationItemResponse
            {
                Id = nr.NotificationId,
                Title = nr.Title,
                Message = nr.Message,
                MessagePreview = SafeMarkDownRerender.ToPlainText(nr.Message),
                NotificationType = type,
                NotificationTypeLabel = NotificationTypeHelper.GetLabel(type),
                ActionUrl = nr.ActionUrl,
                IsRead = nr.IsRead,
                ReadAt = nr.ReadAt.HasValue ? DateTime.SpecifyKind(nr.ReadAt.Value, DateTimeKind.Utc) : null,
                CreatedAt = DateTime.SpecifyKind(nr.CreatedAt, DateTimeKind.Utc)
            };
        }).ToList();

        return new PagedResult<UserNotificationItemResponse>
        {
            Items = items,
            Page = page,
            PageSize = pageSize,
            TotalItems = totalItems
        };
    }

    public async Task<UserNotificationItemResponse?> GetDetailAsync(
        Guid notificationId,
        Guid? currentUserId,
        CancellationToken cancellationToken = default)
    {
        var notif = await _context.Notifications
            .AsNoTracking()
            .FirstOrDefaultAsync(n => n.Id == notificationId, cancellationToken);

        if (notif is null) return null;

        var isBroadcast = string.Equals(
            notif.NotificationType,
            NotificationTypes.Broadcast,
            StringComparison.OrdinalIgnoreCase);

        DateTime? readAt = null;
        bool isRead = isBroadcast;

        if (currentUserId.HasValue)
        {
            var recipient = await _context.NotificationRecipients
                .AsNoTracking()
                .Where(nr => nr.NotificationId == notificationId && nr.UserId == currentUserId.Value)
                .Select(nr => new { nr.IsRead, nr.ReadAt })
                .FirstOrDefaultAsync(cancellationToken);

            if (!isBroadcast && recipient is null)
            {
                return null;
            }

            if (recipient is not null)
            {
                if (!recipient.IsRead)
                {
                    await MarkAsReadAsync(currentUserId.Value, notificationId, cancellationToken);
                    readAt = DateTime.UtcNow;
                }
                else
                {
                    readAt = recipient.ReadAt.HasValue
                        ? DateTime.SpecifyKind(recipient.ReadAt.Value, DateTimeKind.Utc)
                        : null;
                }

                isRead = true;
            }
        }
        else if (!isBroadcast)
        {
            return null;
        }

        var type = notif.NotificationType ?? NotificationTypes.System;
        return new UserNotificationItemResponse
        {
            Id = notif.Id,
            Title = notif.Title,
            Message = notif.Message,
            MessagePreview = SafeMarkDownRerender.ToPlainText(notif.Message),
            NotificationType = type,
            NotificationTypeLabel = NotificationTypeHelper.GetLabel(type),
            ActionUrl = notif.ActionUrl,
            IsRead = isRead,
            ReadAt = readAt,
            CreatedAt = DateTime.SpecifyKind(notif.CreatedAt, DateTimeKind.Utc)
        };
    }

    public async Task<int> GetUnreadCountAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        return await _context.NotificationRecipients
            .AsNoTracking()
            .CountAsync(nr => nr.UserId == userId && !nr.IsRead, cancellationToken);
    }

    public async Task MarkAsReadAsync(Guid userId, Guid notificationId, CancellationToken cancellationToken = default)
    {
        var nowUtc = DateTime.UtcNow;

        await _context.NotificationRecipients
            .Where(nr => nr.UserId == userId && nr.NotificationId == notificationId && !nr.IsRead)
            .ExecuteUpdateAsync(s => s
                .SetProperty(nr => nr.IsRead, true)
                .SetProperty(nr => nr.ReadAt, nowUtc), cancellationToken);
    }

    public async Task MarkAllAsReadAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var nowUtc = DateTime.UtcNow;

        await _context.NotificationRecipients
            .Where(nr => nr.UserId == userId && !nr.IsRead)
            .ExecuteUpdateAsync(s => s
                .SetProperty(nr => nr.IsRead, true)
                .SetProperty(nr => nr.ReadAt, nowUtc), cancellationToken);
    }

    private static string? NormalizeAndValidateActionUrl(string? actionUrl)
    {
        if (string.IsNullOrWhiteSpace(actionUrl)) return null;

        var trimmed = actionUrl.Trim();
        if (trimmed.Length > 500)
        {
            throw new BusinessException("Đường dẫn liên kết tối đa 500 ký tự.");
        }

        if (!trimmed.StartsWith('/') || trimmed.StartsWith("//") || trimmed.StartsWith("/\\"))
        {
            throw new BusinessException("Đường dẫn liên kết không hợp lệ. Chỉ chấp nhận đường dẫn nội bộ bắt đầu bằng '/'.");
        }

        return trimmed;
    }
}