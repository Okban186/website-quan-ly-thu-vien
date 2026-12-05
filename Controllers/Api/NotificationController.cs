using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WebsiteQuanLyThuVien.DTOs.Requests;
using WebsiteQuanLyThuVien.Exceptions;
using WebsiteQuanLyThuVien.Services;

namespace WebsiteQuanLyThuVien.Controllers.Api;

[ApiController]
[Route("api/notifications")]
public class NotificationController : ControllerBase
{
    private readonly INotificationService _notificationService;

    public NotificationController(INotificationService notificationService)
    {
        _notificationService = notificationService;
    }

    [AllowAnonymous]
    [HttpGet("public")]
    public async Task<IActionResult> GetPublicAnnouncements(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 4,
        CancellationToken cancellationToken = default)
        => Ok(await _notificationService.GetPublicAnnouncementsAsync(page, pageSize, cancellationToken));

    [Authorize]
    [HttpGet("me")]
    public async Task<IActionResult> GetMyNotifications(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 10,
        [FromQuery] bool unreadOnly = false,
        CancellationToken cancellationToken = default)
        => Ok(await _notificationService.GetMyNotificationsAsync(GetUserId(), page, pageSize, unreadOnly, cancellationToken));

    [Authorize]
    [HttpGet("unread-count")]
    public async Task<IActionResult> GetUnreadCount(CancellationToken cancellationToken = default)
    {
        var count = await _notificationService.GetUnreadCountAsync(GetUserId(), cancellationToken);
        return Ok(new { unreadCount = count });
    }

    [Authorize]
    [HttpPost("{id:guid}/read")]
    public async Task<IActionResult> MarkAsRead(Guid id, CancellationToken cancellationToken = default)
    {
        await _notificationService.MarkAsReadAsync(GetUserId(), id, cancellationToken);
        return NoContent();
    }

    [Authorize]
    [HttpPost("read-all")]
    public async Task<IActionResult> MarkAllAsRead(CancellationToken cancellationToken = default)
    {
        await _notificationService.MarkAllAsReadAsync(GetUserId(), cancellationToken);
        return NoContent();
    }

    [Authorize(Roles = "ADMIN")]
    [HttpPost("broadcast")]
    public async Task<IActionResult> SendBroadcast(
        [FromBody] CreateBroadcastNotificationRequest request,
        CancellationToken cancellationToken = default)
        => Ok(await _notificationService.SendBroadcastAsync(request, cancellationToken));

    private Guid GetUserId()
    {
        var value = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!Guid.TryParse(value, out var userId))
        {
            throw new BusinessException("Phiên đăng nhập không hợp lệ.", StatusCodes.Status401Unauthorized);
        }

        return userId;
    }
}