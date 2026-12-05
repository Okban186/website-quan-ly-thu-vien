using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WebsiteQuanLyThuVien.Services;

namespace WebsiteQuanLyThuVien.Controllers.Mvc;

[AllowAnonymous]
[Route("notifications")]
public class NotificationController : Controller
{
    private readonly INotificationService _notificationService;

    public NotificationController(INotificationService notificationService)
    {
        _notificationService = notificationService;
    }

    // GET: /Notification hoặc /Notification/Index
    [HttpGet("")]
    public IActionResult Index()
    {
        return View();
    }

    // GET: /Notification/Detail/{id}
    [HttpGet("detail/{id:guid}")]
    public async Task<IActionResult> Detail(Guid id, CancellationToken cancellationToken)
    {
        Guid? currentUserId = null;
        var userIdValue = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (Guid.TryParse(userIdValue, out var parsedUserId))
        {
            currentUserId = parsedUserId;
        }

        var notification = await _notificationService.GetDetailAsync(id, currentUserId, cancellationToken);
        if (notification is null)
        {
            return NotFound();
        }

        return View(notification);
    }
}