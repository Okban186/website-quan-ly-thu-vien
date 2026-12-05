using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using WebsiteQuanLyThuVien.Data;
using WebsiteQuanLyThuVien.DTOs.Requests;
using WebsiteQuanLyThuVien.DTOs.Responses;
using WebsiteQuanLyThuVien.Enums;
using WebsiteQuanLyThuVien.Exceptions;
using WebsiteQuanLyThuVien.Models;
using WebsiteQuanLyThuVien.Models.Payment;
using WebsiteQuanLyThuVien.Services.Notifications;

namespace WebsiteQuanLyThuVien.Services.Payment;

public class PaymentService : IPaymentService
{
    private readonly ApplicationDbContext _context;
    private readonly VnpayOptions _vnpayOptions;
    private readonly INotificationService _notificationService;
    private readonly ILogger<PaymentService> _logger;

    public PaymentService(
       ApplicationDbContext context,
       IOptions<VnpayOptions> vnpayOptions,
       INotificationService notificationService,
       ILogger<PaymentService> logger)
    {
        _context = context;
        _vnpayOptions = vnpayOptions.Value;
        _notificationService = notificationService;
        _logger = logger;
    }

    public async Task<CreateVnpayPaymentResponse> CreateVnpayChargePaymentAsync(
        Guid userId,
        CreateVnpayPaymentRequest request,
        string clientIp,
        string fallbackReturnUrl,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_vnpayOptions.TmnCode) ||
            string.IsNullOrWhiteSpace(_vnpayOptions.HashSecret))
        {
            throw new BusinessException("Hệ thống chưa cấu hình thông tin cổng thanh toán VNPAY.", StatusCodes.Status503ServiceUnavailable);
        }

        var memberId = await _context.LibraryMembers
            .AsNoTracking()
            .Where(m => m.UserId == userId)
            .Select(m => (Guid?)m.Id)
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new BusinessException("Không tìm thấy hồ sơ độc giả.", StatusCodes.Status404NotFound);

        var distinctIds = request.ChargeIds.Distinct().ToList();
        if (!request.PayAllUnpaid && distinctIds.Count == 0)
        {
            throw new BusinessException("Vui lòng chọn ít nhất một khoản phí cần thanh toán.");
        }

        var returnUrl = !string.IsNullOrWhiteSpace(_vnpayOptions.ReturnUrl)
                        && !_vnpayOptions.ReturnUrl.Contains("YOUR_PUBLIC_DOMAIN", StringComparison.OrdinalIgnoreCase)
            ? _vnpayOptions.ReturnUrl.Trim()
            : fallbackReturnUrl;

        await using var dbTx = await _context.Database.BeginTransactionAsync(cancellationToken);

        // Khóa dòng theo độc giả để 2 tab gửi đồng thời phải xếp hàng tuần tự
        await _context.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT 1 FROM library_members WITH (UPDLOCK, ROWLOCK) WHERE id = {memberId}",
            cancellationToken);

        var chargesQuery = _context.Charges
            .Where(c => c.MemberId == memberId && c.Status == ChargeStatus.UNPAID);

        if (!request.PayAllUnpaid)
        {
            chargesQuery = chargesQuery.Where(c => distinctIds.Contains(c.Id));
        }

        var charges = await chargesQuery.ToListAsync(cancellationToken);

        if (charges.Count == 0)
        {
            throw new BusinessException("Không có khoản phí chưa thanh toán nào hợp lệ.");
        }

        if (!request.PayAllUnpaid && charges.Count != distinctIds.Count)
        {
            throw new BusinessException("Một số khoản phí đã được thanh toán hoặc không thuộc tài khoản của bạn.");
        }

        var totalAmount = charges.Sum(c => c.Amount);
        if (totalAmount <= 0)
        {
            throw new BusinessException("Tổng số tiền thanh toán phải lớn hơn 0.");
        }

        var nowUtc = DateTime.UtcNow;

        // Đóng các giao dịch PENDING đã hết hạn
        var expiredPending = await _context.PaymentTransactions
            .Where(t => t.MemberId == memberId
                        && t.Status == PaymentTransactionStatus.PENDING
                        && t.ExpiredAt != null
                        && t.ExpiredAt <= nowUtc)
            .ToListAsync(cancellationToken);

        foreach (var oldTx in expiredPending)
        {
            oldTx.Status = PaymentTransactionStatus.CANCELLED;
            oldTx.UpdatedAt = nowUtc;
        }

        // Kiểm tra giao dịch PENDING / PROCESSING còn hạn đang giữ bất kỳ khoản phí nào trong danh sách
        var targetChargeIds = charges.Select(c => c.Id).ToHashSet();

        var overlappingActiveTxs = await _context.PaymentTransactions
            .Include(t => t.PaymentItems)
            .Where(t => t.MemberId == memberId
                        && (t.Status == PaymentTransactionStatus.PENDING || t.Status == PaymentTransactionStatus.PROCESSING)
                        && (t.ExpiredAt == null || t.ExpiredAt > nowUtc)
                        && t.PaymentItems.Any(pi => targetChargeIds.Contains(pi.ChargeId)))
            .OrderByDescending(t => t.CreatedAt)
            .ToListAsync(cancellationToken);

        if (overlappingActiveTxs.Count > 0)
        {
            var activeTx = overlappingActiveTxs[0];
            var activeChargeIds = activeTx.PaymentItems.Select(pi => pi.ChargeId).ToHashSet();
            var remainingSeconds = activeTx.ExpiredAt.HasValue
                ? (activeTx.ExpiredAt.Value - nowUtc).TotalSeconds
                : 0;

            // Nếu trùng khớp 100% danh sách khoản phí & còn trên 30 giây -> Tái sử dụng đúng mã GD cũ
            if (activeChargeIds.SetEquals(targetChargeIds) &&
                activeTx.TotalAmount == totalAmount &&
                activeTx.ExpiredAt.HasValue &&
                remainingSeconds > 30)
            {
                await _context.SaveChangesAsync(cancellationToken);
                await dbTx.CommitAsync(cancellationToken);

                var reuseOrderInfo = $"Thanh toan {charges.Count} khoan phi thu vien - Ma GD {activeTx.TransactionCode}";
                var reuseUrl = VnpayHelper.BuildPaymentUrl(
                    _vnpayOptions,
                    activeTx.TransactionCode,
                    activeTx.TotalAmount,
                    reuseOrderInfo,
                    clientIp,
                    returnUrl,
                    nowUtc,
                    activeTx.ExpiredAt.Value);

                return new CreateVnpayPaymentResponse
                {
                    PaymentId = activeTx.Id,
                    TransactionCode = activeTx.TransactionCode,
                    TotalAmount = activeTx.TotalAmount,
                    ChargeCount = charges.Count,
                    ExpiredAt = activeTx.ExpiredAt.Value,
                    PaymentUrl = reuseUrl
                };
            }

            // Trùng một phần hoặc giao dịch sắp hết hạn -> Chặn tạo mã chồng chéo
            var minutesLeft = Math.Max(1, (int)Math.Ceiling(remainingSeconds / 60.0));
            throw new BusinessException(
                $"Một số khoản phí đang nằm trong giao dịch {activeTx.TransactionCode} chờ thanh toán (còn khoảng {minutesLeft} phút). Vui lòng hoàn tất giao dịch đang mở hoặc thử lại sau khi hết hạn.",
                StatusCodes.Status409Conflict);
        }

        // 4. Không có giao dịch trùng -> Tạo giao dịch mới
        var expireMinutes = _vnpayOptions.ExpireMinutes > 0 ? _vnpayOptions.ExpireMinutes : 15;
        var expiredAtUtc = nowUtc.AddMinutes(expireMinutes);
        var txnCode = $"TV{nowUtc:yyyyMMddHHmmss}{Random.Shared.Next(1000, 9999)}";

        var transaction = new PaymentTransaction
        {
            Id = Guid.NewGuid(),
            MemberId = memberId,
            TransactionCode = txnCode,
            PaymentMethod = PaymentMethod.ONLINE_PAYMENT,
            Status = PaymentTransactionStatus.PENDING,
            TotalAmount = totalAmount,
            ExpiredAt = expiredAtUtc,
            CreatedAt = nowUtc,
            UpdatedAt = nowUtc
        };

        foreach (var charge in charges)
        {
            transaction.PaymentItems.Add(new PaymentItem
            {
                Id = Guid.NewGuid(),
                PaymentId = transaction.Id,
                ChargeId = charge.Id,
                Amount = charge.Amount,
                CreatedAt = nowUtc
            });
        }

        _context.PaymentTransactions.Add(transaction);
        await _context.SaveChangesAsync(cancellationToken);
        await dbTx.CommitAsync(cancellationToken);

        var orderInfo = $"Thanh toan {charges.Count} khoan phi thu vien - Ma GD {txnCode}";
        var paymentUrl = VnpayHelper.BuildPaymentUrl(
            _vnpayOptions,
            txnCode,
            totalAmount,
            orderInfo,
            clientIp,
            returnUrl,
            nowUtc,
            expiredAtUtc);

        return new CreateVnpayPaymentResponse
        {
            PaymentId = transaction.Id,
            TransactionCode = txnCode,
            TotalAmount = totalAmount,
            ChargeCount = charges.Count,
            ExpiredAt = expiredAtUtc,
            PaymentUrl = paymentUrl
        };
    }

    public async Task<VnpayCallbackResult> ProcessVnpayCallbackAsync(
        IQueryCollection query,
        CancellationToken cancellationToken = default)
    {
        if (!VnpayHelper.ValidateSignature(query, _vnpayOptions.HashSecret))
        {
            _logger.LogWarning("VNPAY callback bị từ chối: sai chữ ký HMAC-SHA512.");
            return new VnpayCallbackResult("97", "Invalid signature", false, false, null, null);
        }

        var txnRef = query["vnp_TxnRef"].ToString().Trim();
        var rawAmount = query["vnp_Amount"].ToString().Trim();
        var responseCode = query["vnp_ResponseCode"].ToString().Trim();
        var transactionStatus = query["vnp_TransactionStatus"].ToString().Trim();

        if (string.IsNullOrWhiteSpace(txnRef))
        {
            return new VnpayCallbackResult("01", "Order not found", false, false, null, null);
        }

        var txMeta = await _context.PaymentTransactions
            .AsNoTracking()
            .Where(t => t.TransactionCode == txnRef)
            .Select(t => new { t.Id, t.MemberId })
            .SingleOrDefaultAsync(cancellationToken);

        if (txMeta is null)
        {
            return new VnpayCallbackResult("01", "Order not found", false, false, txnRef, null);
        }

        await using var dbTx = await _context.Database.BeginTransactionAsync(cancellationToken);

        if (txMeta.MemberId.HasValue)
        {
            // Khóa theo độc giả (đồng bộ thứ tự khóa với CreateVnpayChargePaymentAsync)
            await _context.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM library_members WITH (UPDLOCK, ROWLOCK) WHERE id = {txMeta.MemberId.Value}",
                cancellationToken);
        }
        else
        {
            // Giao dịch đăng ký thẻ (chưa có MemberId) -> khóa dòng payment_transactions
            await _context.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM payment_transactions WITH (UPDLOCK, ROWLOCK) WHERE id = {txMeta.Id}",
                cancellationToken);
        }

        var transaction = await _context.PaymentTransactions
        .Include(t => t.Member)
            .Include(t => t.PaymentItems)
                .ThenInclude(pi => pi.Charge)
            .Include(t => t.CardRegistration)
            .SingleOrDefaultAsync(t => t.Id == txMeta.Id, cancellationToken);

        if (transaction is null)
        {
            return new VnpayCallbackResult("01", "Order not found", false, false, txnRef, null);
        }

        var isCardRegistration = transaction.CardRegistration is not null;

        if (!long.TryParse(rawAmount, NumberStyles.Integer, CultureInfo.InvariantCulture, out var amountTimes100) ||
            amountTimes100 != (long)Math.Round(transaction.TotalAmount * 100m, MidpointRounding.AwayFromZero))
        {
            _logger.LogWarning("VNPAY sai số tiền cho {TxnRef}: nhận {Got}, kỳ vọng {Expected}",
                txnRef, rawAmount, transaction.TotalAmount * 100m);
            return new VnpayCallbackResult("04", "Invalid amount", false, false, txnRef, transaction.TotalAmount, isCardRegistration);
        }

        // Idempotency: giao dịch đã được xác nhận thành công trước đó
        if (transaction.Status == PaymentTransactionStatus.PAID)
        {
            return new VnpayCallbackResult("02", "Order already confirmed", true, false, txnRef, transaction.TotalAmount, isCardRegistration);
        }

        var nowUtc = DateTime.UtcNow;
        var isSuccess = responseCode == "00" &&
                        (string.IsNullOrEmpty(transactionStatus) || transactionStatus == "00");

        if (isSuccess)
        {
            transaction.Status = PaymentTransactionStatus.PAID;
            transaction.UpdatedAt = nowUtc;

            if (isCardRegistration)
            {
                var reg = transaction.CardRegistration!;
                if (reg.Status == CardRegistrationStatus.WAITING_FOR_INFORMATION)
                {
                    reg.Status = CardRegistrationStatus.PENDING;
                    reg.SubmittedAt = nowUtc;
                    reg.UpdatedAt = nowUtc;
                }
            }
            else
            {
                var alreadyPaidIds = transaction.PaymentItems
                    .Where(i => i.Charge.Status == ChargeStatus.PAID)
                    .Select(i => i.ChargeId)
                    .ToList();

                if (alreadyPaidIds.Count > 0)
                {
                    _logger.LogError(
                        "CẢNH BÁO THANH TOÁN TRÙNG: Giao dịch {TxnRef} thành công trên VNPAY nhưng các khoản phí [{ChargeIds}] đã được thanh toán trước đó. Cần kiểm tra hoàn tiền.",
                        txnRef, string.Join(", ", alreadyPaidIds));
                }

                foreach (var item in transaction.PaymentItems)
                {
                    if (item.Charge.Status == ChargeStatus.UNPAID)
                    {
                        item.Charge.Status = ChargeStatus.PAID;
                        item.Charge.UpdatedAt = nowUtc;
                    }
                }
            }

            await _context.SaveChangesAsync(cancellationToken);
            await dbTx.CommitAsync(cancellationToken);

            if (!isCardRegistration && transaction.Member is not null)
            {
                try
                {
                    await _notificationService.SendToUsersAsync(
                        userIds: [transaction.Member.UserId],
                        title: $"Thanh toán thành công giao dịch {txnRef}",
                        message: $"Hệ thống đã ghi nhận khoản thanh toán **{transaction.TotalAmount:N0} VNĐ** cho mã giao dịch `{txnRef}` ({transaction.PaymentItems.Count} khoản phí).\n\nCác khoản phí liên quan đã được gạch nợ trên tài khoản của bạn.",
                        notificationType: NotificationTypes.Payment,
                        actionUrl: NotificationLinks.MyCharges(NotificationLinks.ChargeTabs.Paid),
                        sendEmail: true,
                        cancellationToken: cancellationToken);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Gửi thông báo thanh toán thất bại cho giao dịch {TxnRef}.", txnRef);
                }
            }

            return new VnpayCallbackResult("00", "Confirm Success", true, false, txnRef, transaction.TotalAmount, isCardRegistration);

            return new VnpayCallbackResult("00", "Confirm Success", true, false, txnRef, transaction.TotalAmount, isCardRegistration);
        }

        var isCancelled = responseCode == "24";
        if (transaction.Status == PaymentTransactionStatus.PENDING)
        {
            transaction.Status = isCancelled
                ? PaymentTransactionStatus.CANCELLED
                : PaymentTransactionStatus.FAILED;
            transaction.UpdatedAt = nowUtc;

            await _context.SaveChangesAsync(cancellationToken);
            await dbTx.CommitAsync(cancellationToken);
        }

        return new VnpayCallbackResult("00", "Confirm Success", false, isCancelled, txnRef, transaction.TotalAmount, isCardRegistration);
    }
}