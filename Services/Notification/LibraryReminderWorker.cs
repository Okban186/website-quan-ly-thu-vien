using System.Text;
using Microsoft.EntityFrameworkCore;
using WebsiteQuanLyThuVien.Data;
using WebsiteQuanLyThuVien.DTOs.Requests;
using WebsiteQuanLyThuVien.Enums;

namespace WebsiteQuanLyThuVien.Services.Notifications;

public class LibraryReminderWorker : BackgroundService
{
    private const int DailyRunHourVn = 8;      // Chạy cố định lúc 08:00 sáng giờ VN
    private const int PendingExpireDays = 3;   // Quá 3 ngày chưa duyệt -> hết hạn yêu cầu PENDING
    private const int HoldExpireDays = 3;      // Quá 3 ngày kể từ khi READY_FOR_PICKUP không đến nhận -> hết hạn giữ sách

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<LibraryReminderWorker> _logger;

    public LibraryReminderWorker(
        IServiceScopeFactory scopeFactory,
        ILogger<LibraryReminderWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var vnTz = GetVietnamTimeZone();
        await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            var nowUtc = DateTime.UtcNow;
            var nowVn = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, vnTz);
            var todayRunVn = nowVn.Date.AddHours(DailyRunHourVn);

            if (nowVn < todayRunVn)
            {
                var waitToday = TimeZoneInfo.ConvertTimeToUtc(todayRunVn, vnTz) - nowUtc;
                if (waitToday > TimeSpan.Zero)
                {
                    await Task.Delay(waitToday, stoppingToken);
                }
            }

            await RunDailyScanSafelyAsync(vnTz, stoppingToken);

            var afterUtc = DateTime.UtcNow;
            var afterVn = TimeZoneInfo.ConvertTimeFromUtc(afterUtc, vnTz);
            var nextRunVn = afterVn.Date.AddDays(1).AddHours(DailyRunHourVn);
            var waitTomorrow = TimeZoneInfo.ConvertTimeToUtc(nextRunVn, vnTz) - afterUtc;

            if (waitTomorrow > TimeSpan.Zero)
            {
                await Task.Delay(waitTomorrow, stoppingToken);
            }
        }
    }

    private async Task RunDailyScanSafelyAsync(TimeZoneInfo vnTz, CancellationToken ct)
    {
        try
        {
            var nowUtc = DateTime.UtcNow;
            var nowVn = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, vnTz);
            var todayVn = nowVn.Date;
            var todayStartUtc = TimeZoneInfo.ConvertTimeToUtc(todayVn, vnTz);

            using var scope = _scopeFactory.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var notificationService = scope.ServiceProvider.GetRequiredService<INotificationService>();

            // A. Hết hạn yêu cầu mượn & giữ sách
            await ProcessExpiredPendingRequestsAsync(context, notificationService, nowUtc, vnTz, ct);
            await ProcessExpiredHoldRequestsAsync(context, notificationService, nowUtc, ct);

            // B. Quá hạn sách đang mượn & hết hạn thẻ
            await ProcessOverdueLoansAsync(context, notificationService, nowUtc, vnTz, ct);
            await ProcessExpiredCardsAsync(context, notificationService, nowUtc, vnTz, ct);

            // C. Nhắc nhở trước hạn
            await ProcessDueSoonLoansAsync(context, notificationService, nowUtc, todayVn, todayStartUtc, vnTz, ct);
            await ProcessExpiringCardsAsync(context, notificationService, nowUtc, todayVn, todayStartUtc, vnTz, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi chạy lượt quét nhắc hạn hằng ngày.");
        }
    }

    // ==================== 1. HẾT HẠN YÊU CẦU MƯỢN ĐANG PENDING ====================
    private async Task ProcessExpiredPendingRequestsAsync(
        ApplicationDbContext context,
        INotificationService notificationService,
        DateTime nowUtc,
        TimeZoneInfo vnTz,
        CancellationToken ct)
    {
        var cutoffUtc = nowUtc.AddDays(-PendingExpireDays);

        var expiredRequests = await context.BorrowRequests
            .Include(br => br.Member)
                .ThenInclude(m => m.User)
            .Include(br => br.Items)
                .ThenInclude(i => i.Resource)
            .Where(br => br.Status == BorrowRequestStatus.PENDING
                         && br.CreatedAt <= cutoffUtc)
            .ToListAsync(ct);

        if (expiredRequests.Count == 0) return;

        var notifyList = new List<(Guid UserId, string RequestCode, DateTime CreatedAt, List<string> ExpiredTitles)>();

        foreach (var req in expiredRequests)
        {
            var newlyExpiredTitles = new List<string>();

            foreach (var item in req.Items)
            {
                if (item.Status == BorrowRequestItemStatus.PENDING)
                {
                    item.Status = BorrowRequestItemStatus.EXPIRED;
                    item.UpdatedAt = nowUtc;
                    newlyExpiredTitles.Add(item.Resource?.Title ?? "Tài liệu");
                }
            }

            if (newlyExpiredTitles.Count == 0) continue;

            RecalculateParentRequestStatus(req, nowUtc, expiredNote: $"Tự động hết hạn do quá {PendingExpireDays} ngày chưa được duyệt.");

            if (req.Member?.User is not null && req.Member.User.Status == UserStatus.ACTIVE)
            {
                notifyList.Add((req.Member.UserId, req.RequestCode, req.CreatedAt, newlyExpiredTitles));
            }
        }

        await context.SaveChangesAsync(ct);

        foreach (var entry in notifyList)
        {
            try
            {
                var createdVn = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(entry.CreatedAt, DateTimeKind.Utc), vnTz);
                var sb = new StringBuilder();
                sb.AppendLine($"Yêu cầu mượn mã **`{entry.RequestCode}`** (tạo lúc `{createdVn:dd/MM/yyyy HH:mm}`) đã tự động hết hạn do quá **{PendingExpireDays} ngày** chờ xét duyệt:");
                sb.AppendLine();

                foreach (var title in entry.ExpiredTitles)
                {
                    sb.AppendLine($"- **{title}**");
                }

                sb.AppendLine();
                sb.Append("Nếu vẫn còn nhu cầu mượn, vui lòng tạo yêu cầu mượn mới trên hệ thống.");

                await notificationService.SendToUsersAsync(
                    userIds: [entry.UserId],
                    title: $"Yêu cầu mượn {entry.RequestCode} đã hết hạn chờ duyệt",
                    message: sb.ToString(),
                    notificationType: NotificationTypes.Borrow,
                    actionUrl: NotificationLinks.BorrowManagement(NotificationLinks.BorrowTabs.History),
                    sendEmail: true,
                    cancellationToken: ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Gửi thông báo hết hạn PENDING thất bại cho yêu cầu {RequestCode}.", entry.RequestCode);
            }
        }
    }

    // ==================== 2. HẾT HẠN THỜI GIAN GIỮ TÀI LIỆU (READY_FOR_PICKUP) ====================
    private async Task ProcessExpiredHoldRequestsAsync(
        ApplicationDbContext context,
        INotificationService notificationService,
        DateTime nowUtc,
        CancellationToken ct)
    {
        var cutoffUtc = nowUtc.AddDays(-HoldExpireDays);

        // Chỉ quét các đơn RESERVATION có ít nhất 1 item đang READY_FOR_PICKUP quá hạn giữ
        var candidateRequests = await context.BorrowRequests
            .Include(br => br.Member)
                .ThenInclude(m => m.User)
            .Include(br => br.Items)
                .ThenInclude(i => i.Resource)
            .Where(br => br.RequestType == BorrowRequestType.RESERVATION
                         && br.Items.Any(i => i.Status == BorrowRequestItemStatus.READY_FOR_PICKUP
                                              && i.UpdatedAt <= cutoffUtc))
            .ToListAsync(ct);

        if (candidateRequests.Count == 0) return;

        // Gom toàn bộ LibraryItemId cần nhả về kho trong 1 query
        var libraryItemIdsToRelease = candidateRequests
            .SelectMany(br => br.Items)
            .Where(i => i.Status == BorrowRequestItemStatus.READY_FOR_PICKUP
                        && i.UpdatedAt <= cutoffUtc
                        && i.LibraryItemId.HasValue)
            .Select(i => i.LibraryItemId!.Value)
            .Distinct()
            .ToList();

        var physicalItemsById = libraryItemIdsToRelease.Count > 0
            ? await context.LibraryItems
                .Where(li => libraryItemIdsToRelease.Contains(li.Id))
                .ToDictionaryAsync(li => li.Id, ct)
            : new Dictionary<Guid, Models.LibraryItem>();

        var notifyList = new List<(Guid UserId, string RequestCode, List<string> ExpiredTitles)>();

        await using var dbTx = await context.Database.BeginTransactionAsync(ct);

        foreach (var req in candidateRequests)
        {
            var newlyExpiredTitles = new List<string>();

            foreach (var item in req.Items)
            {
                if (item.Status != BorrowRequestItemStatus.READY_FOR_PICKUP || item.UpdatedAt > cutoffUtc)
                {
                    continue;
                }

                // Nhả bản sao vật lý về kho AVAILABLE
                if (item.LibraryItemId.HasValue &&
                    physicalItemsById.TryGetValue(item.LibraryItemId.Value, out var physicalItem) &&
                    physicalItem.Status != LibraryItemStatus.AVAILABLE)
                {
                    physicalItem.Status = LibraryItemStatus.AVAILABLE;
                }

                item.LibraryItemId = null;
                item.Status = BorrowRequestItemStatus.EXPIRED;
                item.UpdatedAt = nowUtc;
                newlyExpiredTitles.Add(item.Resource?.Title ?? "Tài liệu");
            }

            if (newlyExpiredTitles.Count == 0) continue;

            RecalculateParentRequestStatus(req, nowUtc, expiredNote: $"Hết hạn giữ tài liệu tại quầy sau {HoldExpireDays} ngày.");

            if (req.Member?.User is not null && req.Member.User.Status == UserStatus.ACTIVE)
            {
                notifyList.Add((req.Member.UserId, req.RequestCode, newlyExpiredTitles));
            }
        }

        await context.SaveChangesAsync(ct);
        await dbTx.CommitAsync(ct);

        foreach (var entry in notifyList)
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine($"Các tài liệu sau trong yêu cầu mã **`{entry.RequestCode}`** đã bị hủy tự động do quá thời hạn giữ sách (**{HoldExpireDays} ngày**) mà bạn chưa đến quầy nhận:");
                sb.AppendLine();

                foreach (var title in entry.ExpiredTitles)
                {
                    sb.AppendLine($"- **{title}**");
                }

                sb.AppendLine();
                sb.Append("Các bản sao tài liệu đã được hoàn trả lại kho. Vui lòng đặt mượn lại nếu bạn vẫn có nhu cầu.");

                await notificationService.SendToUsersAsync(
                    userIds: [entry.UserId],
                    title: $"Hết hạn giữ sách cho yêu cầu {entry.RequestCode}",
                    message: sb.ToString(),
                    notificationType: NotificationTypes.Borrow,
                    actionUrl: NotificationLinks.BorrowManagement(NotificationLinks.BorrowTabs.History),
                    sendEmail: true,
                    cancellationToken: ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Gửi thông báo hết hạn giữ sách thất bại cho yêu cầu {RequestCode}.", entry.RequestCode);
            }
        }
    }

    // ==================== 3. SÁCH QUÁ HẠN TRẢ ====================
    private async Task ProcessOverdueLoansAsync(
        ApplicationDbContext context,
        INotificationService notificationService,
        DateTime nowUtc,
        TimeZoneInfo vnTz,
        CancellationToken ct)
    {
        var overdueItems = await context.LoanItems
            .AsNoTracking()
            .Where(li => li.Status == LoanItemStatus.BORROWED && li.DueAt < nowUtc)
            .Select(li => new
            {
                li.Id,
                li.DueAt,
                UserId = li.Loan.Member.UserId,
                UserActive = li.Loan.Member.User.Status == UserStatus.ACTIVE,
                BookTitle = li.LibraryItem.Resource.Title
            })
            .ToListAsync(ct);

        if (overdueItems.Count == 0) return;

        var ids = overdueItems.Select(x => x.Id).ToList();
        await context.LoanItems
            .Where(li => ids.Contains(li.Id))
            .ExecuteUpdateAsync(s => s
                .SetProperty(li => li.Status, LoanItemStatus.OVERDUE)
                .SetProperty(li => li.UpdatedAt, nowUtc), ct);

        foreach (var group in overdueItems.Where(x => x.UserActive).GroupBy(x => x.UserId))
        {
            try
            {
                var items = group.OrderBy(x => x.DueAt).ToList();
                var sb = new StringBuilder();
                sb.AppendLine($"Bạn có **{items.Count} tài liệu đã quá hạn trả**:");
                sb.AppendLine();

                foreach (var item in items)
                {
                    var dueVn = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(item.DueAt, DateTimeKind.Utc), vnTz);
                    sb.AppendLine($"- **{item.BookTitle}** — Hạn trả: `{dueVn:dd/MM/yyyy HH:mm}`");
                }

                sb.AppendLine();
                sb.Append("Vui lòng hoàn trả sách tại thư viện sớm để tránh phát sinh thêm phí phạt.");

                await notificationService.SendToUsersAsync(
                    userIds: [group.Key],
                    title: items.Count == 1
                        ? $"Quá hạn trả sách: {items[0].BookTitle}"
                        : $"Cảnh báo: {items.Count} tài liệu đã quá hạn trả",
                    message: sb.ToString(),
                    notificationType: NotificationTypes.Borrow,
                    actionUrl: NotificationLinks.BorrowManagement(NotificationLinks.BorrowTabs.Borrowed),
                    sendEmail: true,
                    cancellationToken: ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Gửi thông báo quá hạn sách thất bại cho User {UserId}.", group.Key);
            }
        }
    }

    // ==================== 4. THẺ ĐÃ HẾT HẠN ====================
    private async Task ProcessExpiredCardsAsync(
        ApplicationDbContext context,
        INotificationService notificationService,
        DateTime nowUtc,
        TimeZoneInfo vnTz,
        CancellationToken ct)
    {
        var expiredCards = await context.LibraryCards
            .AsNoTracking()
            .Where(c => c.Status == LibraryCardStatus.ACTIVE
                        && c.ExpiredAt.HasValue
                        && c.ExpiredAt.Value <= nowUtc)
            .Select(c => new
            {
                c.Id,
                c.CardNumber,
                ExpiredAt = c.ExpiredAt!.Value,
                UserId = c.Member.UserId,
                UserActive = c.Member.User.Status == UserStatus.ACTIVE
            })
            .ToListAsync(ct);

        if (expiredCards.Count == 0) return;

        var ids = expiredCards.Select(c => c.Id).ToList();
        await context.LibraryCards
            .Where(c => ids.Contains(c.Id))
            .ExecuteUpdateAsync(s => s
                .SetProperty(c => c.Status, LibraryCardStatus.EXPIRED)
                .SetProperty(c => c.UpdatedAt, nowUtc), ct);

        foreach (var card in expiredCards.Where(c => c.UserActive))
        {
            try
            {
                var expVn = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(card.ExpiredAt, DateTimeKind.Utc), vnTz);
                var message =
                    $"Thẻ thư viện số **`{card.CardNumber}`** của bạn đã hết hạn kể từ ngày **`{expVn:dd/MM/yyyy}`**.\n\n" +
                    "Vui lòng liên hệ quầy thủ thư để gia hạn thẻ nhằm tiếp tục mượn tài liệu.";

                await notificationService.SendToUsersAsync(
                    userIds: [card.UserId],
                    title: "Thẻ thư viện của bạn đã hết hạn",
                    message: message,
                    notificationType: NotificationTypes.Card,
                    actionUrl: NotificationLinks.Account(NotificationLinks.AccountTabs.Card),
                    sendEmail: true,
                    cancellationToken: ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Gửi thông báo hết hạn thẻ thất bại cho User {UserId}.", card.UserId);
            }
        }
    }

    // ==================== 5. NHẮC SÁCH SẮP HẾT HẠN (3 NGÀY & 1 NGÀY) ====================
    private async Task ProcessDueSoonLoansAsync(
        ApplicationDbContext context,
        INotificationService notificationService,
        DateTime nowUtc,
        DateTime todayVn,
        DateTime todayStartUtc,
        TimeZoneInfo vnTz,
        CancellationToken ct)
    {
        var upperBoundUtc = nowUtc.AddDays(4);

        var candidates = await context.LoanItems
            .AsNoTracking()
            .Where(li => li.Status == LoanItemStatus.BORROWED
                         && li.DueAt > nowUtc
                         && li.DueAt <= upperBoundUtc
                         && li.Loan.Member.User.Status == UserStatus.ACTIVE)
            .Select(li => new
            {
                li.DueAt,
                UserId = li.Loan.Member.UserId,
                BookTitle = li.LibraryItem.Resource.Title
            })
            .ToListAsync(ct);

        var matched = candidates
            .Select(x =>
            {
                var dueVn = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(x.DueAt, DateTimeKind.Utc), vnTz);
                var daysLeft = (dueVn.Date - todayVn).Days;
                return new { x.UserId, x.BookTitle, DueVn = dueVn, DaysLeft = daysLeft };
            })
            .Where(x => x.DaysLeft is 3 or 1)
            .ToList();

        if (matched.Count == 0) return;

        var remindedToday = (await context.NotificationRecipients
            .AsNoTracking()
            .Where(nr => nr.Notification.NotificationType == NotificationTypes.LoanReminder
                         && nr.Notification.CreatedAt >= todayStartUtc)
            .Select(nr => nr.UserId)
            .Distinct()
            .ToListAsync(ct))
            .ToHashSet();

        foreach (var group in matched.GroupBy(x => x.UserId))
        {
            if (remindedToday.Contains(group.Key)) continue;

            try
            {
                var items = group.OrderBy(x => x.DueVn).ToList();
                var sb = new StringBuilder();
                sb.AppendLine($"Bạn có **{items.Count} tài liệu** sắp đến hạn trả:");
                sb.AppendLine();

                foreach (var item in items)
                {
                    sb.AppendLine($"- **{item.BookTitle}** — Hạn trả: `{item.DueVn:dd/MM/yyyy HH:mm}` (còn **{item.DaysLeft} ngày**)");
                }

                sb.AppendLine();
                sb.Append("Vui lòng hoàn trả đúng hạn hoặc gia hạn trực tuyến trong mục **Hoạt động mượn**.");

                await notificationService.SendToUsersAsync(
                    userIds: [group.Key],
                    title: items.Count == 1
                        ? $"Sắp đến hạn trả sách (còn {items[0].DaysLeft} ngày): {items[0].BookTitle}"
                        : $"Nhắc nhở: {items.Count} tài liệu sắp đến hạn trả",
                    message: sb.ToString(),
                    notificationType: NotificationTypes.LoanReminder,
                    actionUrl: NotificationLinks.BorrowManagement(NotificationLinks.BorrowTabs.Borrowed),
                    sendEmail: true,
                    cancellationToken: ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Gửi thông báo nhắc hạn sách thất bại cho User {UserId}.", group.Key);
            }
        }
    }

    // ==================== 6. NHẮC THẺ SẮP HẾT HẠN (7 NGÀY & 3 NGÀY) ====================
    private async Task ProcessExpiringCardsAsync(
        ApplicationDbContext context,
        INotificationService notificationService,
        DateTime nowUtc,
        DateTime todayVn,
        DateTime todayStartUtc,
        TimeZoneInfo vnTz,
        CancellationToken ct)
    {
        var upperBoundUtc = nowUtc.AddDays(8);

        var cards = await context.LibraryCards
            .AsNoTracking()
            .Where(c => c.Status == LibraryCardStatus.ACTIVE
                        && c.ExpiredAt.HasValue
                        && c.ExpiredAt.Value > nowUtc
                        && c.ExpiredAt.Value <= upperBoundUtc
                        && c.Member.MembershipStatus == LibraryMembershipStatus.ACTIVE
                        && c.Member.User.Status == UserStatus.ACTIVE)
            .Select(c => new
            {
                c.CardNumber,
                ExpiredAt = c.ExpiredAt!.Value,
                UserId = c.Member.UserId
            })
            .ToListAsync(ct);

        var matched = cards
            .Select(c =>
            {
                var expVn = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(c.ExpiredAt, DateTimeKind.Utc), vnTz);
                var daysLeft = (expVn.Date - todayVn).Days;
                return new { c.UserId, c.CardNumber, ExpVn = expVn, DaysLeft = daysLeft };
            })
            .Where(x => x.DaysLeft is 7 or 3)
            .ToList();

        if (matched.Count == 0) return;

        var remindedToday = (await context.NotificationRecipients
            .AsNoTracking()
            .Where(nr => nr.Notification.NotificationType == NotificationTypes.CardReminder
                         && nr.Notification.CreatedAt >= todayStartUtc)
            .Select(nr => nr.UserId)
            .Distinct()
            .ToListAsync(ct))
            .ToHashSet();

        foreach (var card in matched)
        {
            if (remindedToday.Contains(card.UserId)) continue;

            try
            {
                var message =
                    $"Thẻ thư viện số **`{card.CardNumber}`** của bạn sẽ hết hạn vào ngày **`{card.ExpVn:dd/MM/yyyy}`** (còn **{card.DaysLeft} ngày**).\n\n" +
                    "Vui lòng liên hệ quầy thủ thư để gia hạn thẻ trước khi hết hạn.";

                await notificationService.SendToUsersAsync(
                    userIds: [card.UserId],
                    title: $"Thẻ thư viện sắp hết hạn (còn {card.DaysLeft} ngày)",
                    message: message,
                    notificationType: NotificationTypes.CardReminder,
                    actionUrl: NotificationLinks.Account(NotificationLinks.AccountTabs.Card),
                    sendEmail: true,
                    cancellationToken: ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Gửi thông báo nhắc hạn thẻ thất bại cho User {UserId}.", card.UserId);
            }
        }
    }

    // Tính lại trạng thái đơn cha theo toàn bộ item (đúng với nghiệp vụ duyệt/giao từng cuốn)
    private static void RecalculateParentRequestStatus(
        Models.BorrowRequest req,
        DateTime nowUtc,
        string expiredNote)
    {
        var activeStatuses = req.Items
            .Select(i => i.Status)
            .Where(s => s != BorrowRequestItemStatus.CANCELLED
                     && s != BorrowRequestItemStatus.REJECTED
                     && s != BorrowRequestItemStatus.EXPIRED
                     && s != BorrowRequestItemStatus.COMPLETED)
            .ToList();

        if (activeStatuses.Count == 0)
        {
            bool hasCompleted = req.Items.Any(i => i.Status == BorrowRequestItemStatus.COMPLETED);
            req.Status = hasCompleted ? BorrowRequestStatus.COMPLETED : BorrowRequestStatus.EXPIRED;
        }
        else if (activeStatuses.Contains(BorrowRequestItemStatus.READY_FOR_PICKUP))
        {
            req.Status = BorrowRequestStatus.READY_FOR_PICKUP;
        }
        else if (activeStatuses.Contains(BorrowRequestItemStatus.APPROVED))
        {
            req.Status = BorrowRequestStatus.APPROVED;
        }
        else
        {
            req.Status = BorrowRequestStatus.PENDING;
        }

        req.Note = string.IsNullOrWhiteSpace(req.Note)
            ? expiredNote
            : $"{req.Note} | {expiredNote}";
        req.UpdatedAt = nowUtc;
    }

    private static TimeZoneInfo GetVietnamTimeZone()
    {
        foreach (var id in new[] { "Asia/Ho_Chi_Minh", "SE Asia Standard Time" })
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
            catch (TimeZoneNotFoundException) { }
        }
        return TimeZoneInfo.CreateCustomTimeZone("VN", TimeSpan.FromHours(7), "Vietnam", "Vietnam");
    }
}