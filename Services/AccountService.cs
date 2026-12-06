using System.Net.Mail;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using WebsiteQuanLyThuVien.Data;
using WebsiteQuanLyThuVien.DTOs.Requests;
using WebsiteQuanLyThuVien.Enums;
using WebsiteQuanLyThuVien.Exceptions;
using WebsiteQuanLyThuVien.Models;
using WebsiteQuanLyThuVien.Services.Notifications;
using WebsiteQuanLyThuVien.ViewModels;

namespace WebsiteQuanLyThuVien.Services;

public class AccountService : IAccountService
{
    public const int CardRenewalWindowDays = 30;
    public const decimal CardRenewalFeeAmount = 50_000m;

    private readonly ApplicationDbContext _context;
    private readonly IPasswordHasher<User> _passwordHasher;
    private readonly INotificationService _notificationService;
    private readonly ILogger<AccountService> _logger;

    public AccountService(
        ApplicationDbContext context,
        IPasswordHasher<User> passwordHasher,
        INotificationService notificationService,
        ILogger<AccountService> logger)
    {
        _context = context;
        _passwordHasher = passwordHasher;
        _notificationService = notificationService;
        _logger = logger;
    }

    public async Task<UserAccountViewModel?> GetUserProfileAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var rawData = await _context.Users
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new
            {
                User = u,
                MemberId = _context.LibraryMembers
                    .Where(m => m.UserId == u.Id)
                    .Select(m => (Guid?)m.Id)
                    .FirstOrDefault(),
                IsStaff = _context.UserRoles
                    .Where(ur => ur.UserId == u.Id)
                    .Join(_context.Roles, ur => ur.RoleId, r => r.Id, (ur, r) => r.Name)
                    .Any(roleName => roleName != "MEMBER")
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (rawData == null) return null;

        if (!rawData.MemberId.HasValue)
        {
            return new UserAccountViewModel
            {
                FullName = rawData.User.FullName,
                Quota = rawData.IsStaff ? 10 : 5,
                Email = rawData.User.Email,
                Phone = rawData.User.Phone,
                BirthDate = rawData.User.DateOfBirth?.ToString("dd/MM/yyyy"),
                IdCard = rawData.User.CitizenId,
                Address = rawData.User.Address,
                CardNumber = "Chưa có thẻ",
                CardIssueDate = "",
                CardStatus = null,
                CardExpiryDate = "",
                CanRenewCard = false,
                DaysUntilExpiry = null,
                CardRenewalFee = CardRenewalFeeAmount,
                TotalBorrowed = 0,
                BorrowedCount = 0,
                OverdueCount = 0,
                UnpaidFines = 0
            };
        }

        Guid memberId = rawData.MemberId.Value;
        var nowUtc = DateTime.UtcNow;

        // Lấy thẻ mới nhất (tránh bốc nhầm thẻ cũ nếu từng cấp lại thẻ)
        var currentCard = await _context.LibraryCards
            .Where(c => c.MemberId == memberId)
            .OrderByDescending(c => c.IssuedAt)
            .FirstOrDefaultAsync(cancellationToken);

        // Chỉ chuyển từ ACTIVE -> EXPIRED, tránh ghi đè thẻ đang BLOCKED
        if (currentCard != null
            && currentCard.Status == LibraryCardStatus.ACTIVE
            && currentCard.ExpiredAt.HasValue)
        {
            var expiredAtUtc = DateTime.SpecifyKind(currentCard.ExpiredAt.Value, DateTimeKind.Utc);
            if (expiredAtUtc <= nowUtc)
            {
                currentCard.Status = LibraryCardStatus.EXPIRED;
                currentCard.UpdatedAt = nowUtc;
                await _context.SaveChangesAsync(cancellationToken);
            }
        }

        // Xác định quyền gia hạn: cho phép khi thẻ EXPIRED hoặc ACTIVE còn <= 30 ngày
        bool canRenewCard = false;
        int? daysUntilExpiry = null;

        if (currentCard != null && currentCard.Status != LibraryCardStatus.BLOCKED)
        {
            if (currentCard.Status == LibraryCardStatus.EXPIRED)
            {
                canRenewCard = true;
                daysUntilExpiry = 0;
            }
            else if (currentCard.Status == LibraryCardStatus.ACTIVE && currentCard.ExpiredAt.HasValue)
            {
                var expiredAtUtc = DateTime.SpecifyKind(currentCard.ExpiredAt.Value, DateTimeKind.Utc);
                daysUntilExpiry = Math.Max(0, (int)Math.Ceiling((expiredAtUtc - nowUtc).TotalDays));
                canRenewCard = expiredAtUtc <= nowUtc.AddDays(CardRenewalWindowDays);
            }
        }

        // Thống kê đồng nhất theo đơn vị cuốn sách (LoanItems)
        var memberStats = await _context.LibraryMembers
            .AsNoTracking()
            .Where(m => m.Id == memberId)
            .Select(m => new
            {
                TotalBorrowed = _context.LoanItems
                    .Count(li => _context.Loans.Any(l => l.Id == li.LoanId && l.MemberId == memberId)),

                BorrowedCount = _context.LoanItems
                    .Count(li => _context.Loans.Any(l => l.Id == li.LoanId && l.MemberId == memberId)
                              && (li.Status == LoanItemStatus.BORROWED || li.Status == LoanItemStatus.OVERDUE)),

                OverdueCount = _context.LoanItems
                    .Count(li => _context.Loans.Any(l => l.Id == li.LoanId && l.MemberId == memberId)
                              && li.Status == LoanItemStatus.OVERDUE),

                UnpaidFines = _context.Charges
                    .Where(ch => ch.MemberId == memberId && ch.Status == ChargeStatus.UNPAID)
                    .Sum(ch => (decimal?)ch.Amount) ?? 0
            })
            .FirstOrDefaultAsync(cancellationToken);

        return new UserAccountViewModel
        {
            FullName = rawData.User.FullName,
            Quota = rawData.IsStaff ? 10 : 5,
            Email = rawData.User.Email,
            Phone = rawData.User.Phone,
            BirthDate = rawData.User.DateOfBirth?.ToString("dd/MM/yyyy"),
            IdCard = rawData.User.CitizenId,
            Address = rawData.User.Address,

            CardNumber = currentCard?.CardNumber ?? "Chưa có thẻ",
            CardIssueDate = currentCard?.IssuedAt?.ToLocalTime().ToString("dd/MM/yyyy") ?? "",
            CardStatus = currentCard?.Status.ToString(),
            CardExpiryDate = currentCard?.ExpiredAt?.ToLocalTime().ToString("dd/MM/yyyy") ?? "",
            CanRenewCard = canRenewCard,
            DaysUntilExpiry = daysUntilExpiry,
            CardRenewalFee = CardRenewalFeeAmount,

            TotalBorrowed = memberStats?.TotalBorrowed ?? 0,
            BorrowedCount = memberStats?.BorrowedCount ?? 0,
            OverdueCount = memberStats?.OverdueCount ?? 0,
            UnpaidFines = memberStats?.UnpaidFines ?? 0
        };
    }

    public async Task<bool> ChangePasswordAsync(string userIdStr, ChangePasswordRequest request, CancellationToken cancellationToken = default)
    {
        if (!Guid.TryParse(userIdStr, out var userId)) throw new BusinessException("Tài khoản không hợp lệ", StatusCodes.Status403Forbidden);

        if (string.IsNullOrEmpty(request.CurrentPassword)) throw new BusinessException("Vui lòng nhập mật khẩu hiện tại");
        if (string.IsNullOrEmpty(request.ConfirmPassword) || string.IsNullOrEmpty(request.NewPassword)) throw new BusinessException("Vui lòng nhập mật khẩu mới");
        if (request.ConfirmPassword.CompareTo(request.NewPassword) != 0) throw new BusinessException("Mật khẩu mới với mật khẩu xác nhận không khớp");

        var user = await _context.Users
            .FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);

        if (user == null) throw new BusinessException("Tài khoản không hợp lệ", StatusCodes.Status403Forbidden);

        var verificationResult = _passwordHasher.VerifyHashedPassword(user, user.PasswordHash, request.CurrentPassword);

        if (verificationResult == PasswordVerificationResult.Failed)
        {
            throw new BusinessException("Mật khẩu hiện tại không chính xác.", StatusCodes.Status400BadRequest);
        }

        user.PasswordHash = _passwordHasher.HashPassword(user, request.NewPassword);
        user.UpdatedAt = DateTime.UtcNow;

        await _context.SaveChangesAsync(cancellationToken);

        try
        {
            await _notificationService.SendToUsersAsync(
                userIds: [userId],
                title: "Mật khẩu tài khoản vừa được thay đổi",
                message: "Mật khẩu đăng nhập tài khoản Thư Viện Thành Phố của bạn vừa được cập nhật thành công.\n\nNếu bạn không thực hiện thao tác này, vui lòng liên hệ quản trị viên ngay lập tức.",
                notificationType: NotificationTypes.System,
                actionUrl: NotificationLinks.Account(NotificationLinks.AccountTabs.Security),
                sendEmail: true,
                cancellationToken: cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Gửi thông báo đổi mật khẩu thất bại cho User {UserId}.", userId);
        }

        return true;
    }

    public async Task UpdateContactAsync(string userIdStr, UpdateUserContactRequest request, CancellationToken cancellationToken = default)
    {
        if (!Guid.TryParse(userIdStr, out var userId))
        {
            throw new BusinessException("ID người dùng không hợp lệ.", StatusCodes.Status400BadRequest);
        }

        if (string.IsNullOrWhiteSpace(request.Phone))
            throw new BusinessException("Số điện thoại không được để trống.", StatusCodes.Status400BadRequest);

        var phoneRegex = new Regex(@"^(03|05|07|08|09)\d{8}$");

        if (!phoneRegex.IsMatch(request.Phone.Trim()))
        {
            throw new BusinessException("Số điện thoại không hợp lệ (phải gồm 10 chữ số và bắt đầu bằng các đầu số 03, 05, 07, 08, 09).", StatusCodes.Status400BadRequest);
        }

        if (string.IsNullOrWhiteSpace(request.Address))
            throw new BusinessException("Địa chỉ không được để trống.", StatusCodes.Status400BadRequest);

        if (string.IsNullOrWhiteSpace(request.Email) || !IsValidEmail(request.Email))
            throw new BusinessException("Email không hợp lệ hoặc để trống.", StatusCodes.Status400BadRequest);

        var cleanedEmail = request.Email.Trim().ToLower();
        var cleanedPhone = request.Phone.Trim();

        var user = await _context.Users.FindAsync([userId], cancellationToken);
        if (user == null)
        {
            throw new BusinessException("Không tìm thấy thông tin tài khoản.", StatusCodes.Status404NotFound);
        }

        bool isEmailOrPhoneTaken = await _context.Users.AnyAsync(u =>
            u.Id != userId && (u.Email.ToLower() == cleanedEmail || u.Phone == cleanedPhone), cancellationToken);

        if (isEmailOrPhoneTaken)
        {
            throw new BusinessException("Email hoặc số điện thoại đã được sử dụng bởi tài khoản khác.", StatusCodes.Status400BadRequest);
        }

        user.Phone = cleanedPhone;
        user.Email = cleanedEmail;
        user.Address = request.Address.Trim();
        user.UpdatedAt = DateTime.UtcNow;

        await _context.SaveChangesAsync(cancellationToken);
    }

    public async Task ReportLostCardAsync(string userIdStr, CancellationToken cancellationToken = default)
    {
        if (!Guid.TryParse(userIdStr, out var userId))
        {
            throw new BusinessException("ID người dùng không hợp lệ.", StatusCodes.Status400BadRequest);
        }

        var member = await _context.LibraryMembers
            .FirstOrDefaultAsync(m => m.UserId == userId, cancellationToken);

        if (member == null)
        {
            throw new BusinessException("Tài khoản chưa đăng ký thành viên thư viện.", StatusCodes.Status404NotFound);
        }

        var card = await _context.LibraryCards
            .Where(c => c.MemberId == member.Id)
            .OrderByDescending(c => c.IssuedAt)
            .FirstOrDefaultAsync(cancellationToken);

        if (card == null)
        {
            throw new BusinessException("Không tìm thấy thông tin thẻ thư viện.", StatusCodes.Status404NotFound);
        }

        if (card.Status == LibraryCardStatus.BLOCKED)
        {
            throw new BusinessException("Thẻ của bạn đã bị khóa (báo mất) trước đó rồi.", StatusCodes.Status400BadRequest);
        }

        card.Status = LibraryCardStatus.BLOCKED;
        card.UpdatedAt = DateTime.UtcNow;

        _context.LibraryCards.Update(card);
        await _context.SaveChangesAsync(cancellationToken);

        try
        {
            await _notificationService.SendToUsersAsync(
                userIds: [userId],
                title: "Thẻ thư viện của bạn đã được tạm khóa",
                message: $"Thẻ thư viện số **`{card.CardNumber}`** đã được chuyển sang trạng thái **Tạm khóa** theo yêu cầu báo mất.\n\nVui lòng mang theo giấy tờ tùy thân tới quầy thủ thư để mở khóa (nếu tìm lại được) hoặc làm thủ tục cấp lại thẻ.",
                notificationType: NotificationTypes.Card,
                actionUrl: NotificationLinks.Account(NotificationLinks.AccountTabs.Card),
                sendEmail: true,
                cancellationToken: cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Gửi thông báo báo mất thẻ thất bại cho User {UserId}.", userId);
        }
    }

    private bool IsValidEmail(string email)
    {
        try
        {
            var mailAddress = new MailAddress(email);
            return true;
        }
        catch
        {
            return false;
        }
    }
}