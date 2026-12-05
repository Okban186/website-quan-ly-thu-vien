using Microsoft.EntityFrameworkCore;
using WebsiteQuanLyThuVien.Data;
using WebsiteQuanLyThuVien.DTOs.Requests;
using WebsiteQuanLyThuVien.Enums;
using WebsiteQuanLyThuVien.Exceptions;
using WebsiteQuanLyThuVien.Models;
using WebsiteQuanLyThuVien.Services.Notifications;

namespace WebsiteQuanLyThuVien.Services;

public class LoanRenewalService : ILoanRenewalService
{
    private readonly ApplicationDbContext _context;
    private readonly INotificationService _notificationService;
    private readonly ILogger<LoanRenewalService> _logger;

    public LoanRenewalService(
        ApplicationDbContext context,
        INotificationService notificationService,
        ILogger<LoanRenewalService> logger)
    {
        _context = context;
        _notificationService = notificationService;
        _logger = logger;
    }

    public async Task<bool> RenewLoanItemAsync(
        Guid loanItemId,
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        var nowUtc = DateTime.UtcNow;

        var loanItem = await _context.LoanItems
            .Include(li => li.Loan)
                .ThenInclude(l => l.Member)
            .Include(li => li.LibraryItem)
                .ThenInclude(i => i.Resource)
            .FirstOrDefaultAsync(li => li.Id == loanItemId, cancellationToken);

        if (loanItem == null || loanItem.Status != LoanItemStatus.BORROWED)
            throw new BusinessException("Tài liệu không tồn tại, đã hoàn trả hoặc đã quá hạn, không thể gia hạn.");

        if (loanItem.Loan.Member.UserId != userId)
            throw new BusinessException("Bạn không có quyền xử lý yêu cầu gia hạn cho tài liệu này.");

        var daysLeft = (int)Math.Ceiling((loanItem.DueAt - nowUtc).TotalDays);
        if (daysLeft < 0 || daysLeft > 3)
            throw new BusinessException($"Yêu cầu thất bại. Bạn chỉ được phép gia hạn khi thời hạn trả còn từ 0 đến 3 ngày (Hiện tại bạn còn {daysLeft} ngày).");

        int renewalCount = await _context.LoanRenewals.CountAsync(lr => lr.LoanItemId == loanItemId, cancellationToken);
        if (renewalCount >= 1)
            throw new BusinessException("Tài liệu này đã đạt giới hạn số lần gia hạn tối đa (1 lần).");

        var oldDueAt = loanItem.DueAt;
        var newDueAt = oldDueAt.Date.AddDays(7).AddHours(23).AddMinutes(59);

        var renewal = new LoanRenewal
        {
            Id = Guid.NewGuid(),
            LoanItemId = loanItemId,
            OldDueAt = oldDueAt,
            NewDueAt = newDueAt,
            RenewedBy = userId,
            CreatedAt = nowUtc
        };
        _context.LoanRenewals.Add(renewal);

        loanItem.DueAt = newDueAt;
        loanItem.UpdatedAt = nowUtc;

        await _context.SaveChangesAsync(cancellationToken);

        try
        {
            var bookTitle = loanItem.LibraryItem?.Resource?.Title ?? "tài liệu đang mượn";
            await _notificationService.SendToUsersAsync(
                userIds: [userId],
                title: "Gia hạn tài liệu thành công",
                message: $"Tài liệu **{bookTitle}** đã được gia hạn thêm **7 ngày**.\n\n- **Hạn trả mới:** {newDueAt.ToLocalTime():dd/MM/yyyy HH:mm}",
                notificationType: NotificationTypes.Borrow,
                actionUrl: NotificationLinks.BorrowManagement(NotificationLinks.BorrowTabs.Borrowed),
                sendEmail: true,
                cancellationToken: cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Gửi thông báo gia hạn thất bại cho LoanItem {LoanItemId}.", loanItemId);
        }

        return true;
    }
}