using WebsiteQuanLyThuVien.DTOs;
using WebsiteQuanLyThuVien.DTOs.Requests;
using WebsiteQuanLyThuVien.DTOs.Responses;

namespace WebsiteQuanLyThuVien.Services;

public interface INotificationService
{
    Task<BroadcastResultResponse> SendBroadcastAsync(CreateBroadcastNotificationRequest request, CancellationToken cancellationToken = default);

    Task<Guid> SendToUsersAsync(IReadOnlyList<Guid> userIds, string title, string message, string notificationType, string? actionUrl = null, bool sendEmail = false, CancellationToken cancellationToken = default);

    Task<PagedResult<PublicAnnouncementItemResponse>> GetPublicAnnouncementsAsync(int page = 1, int pageSize = 4, CancellationToken cancellationToken = default);

    Task<PagedResult<UserNotificationItemResponse>> GetMyNotificationsAsync(Guid userId, int page = 1, int pageSize = 10, bool unreadOnly = false, CancellationToken cancellationToken = default);

    Task<UserNotificationItemResponse?> GetDetailAsync(Guid notificationId, Guid? currentUserId, CancellationToken cancellationToken = default);

    Task<int> GetUnreadCountAsync(Guid userId, CancellationToken cancellationToken = default);

    Task MarkAsReadAsync(Guid userId, Guid notificationId, CancellationToken cancellationToken = default);

    Task MarkAllAsReadAsync(Guid userId, CancellationToken cancellationToken = default);
}