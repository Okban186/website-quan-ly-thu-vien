using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;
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
    private const int ReuseThresholdSeconds = 30;
    private const int ExpiryGraceSeconds = 10;
    private const string CardRenewalChargeTypeCode = "CARD_RENEWAL";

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
        EnsureVnpayConfigured();

        var memberId = await _context.LibraryMembers
            .AsNoTracking()
            .Where(m => m.UserId == userId)
            .Select(m => (Guid?)m.Id)
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new BusinessException("Không tìm thấy hồ sơ độc giả.", StatusCodes.Status404NotFound);

        var distinctIds = (request.ChargeIds ?? []).Distinct().ToList();
        if (!request.PayAllUnpaid && distinctIds.Count == 0)
        {
            throw new BusinessException("Vui lòng chọn ít nhất một khoản phí cần thanh toán.");
        }

        var returnUrl = ResolveReturnUrl(fallbackReturnUrl);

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
        var expiredCutoffUtc = nowUtc.AddSeconds(-ExpiryGraceSeconds);

        await CancelExpiredPendingTransactionsAsync(memberId, expiredCutoffUtc, nowUtc, cancellationToken);

        var targetChargeIds = charges.Select(c => c.Id).ToHashSet();

        var overlappingActiveTxs = await _context.PaymentTransactions
            .Include(t => t.PaymentItems)
            .Where(t => t.MemberId == memberId
                        && (t.Status == PaymentTransactionStatus.PENDING || t.Status == PaymentTransactionStatus.PROCESSING)
                        && (t.ExpiredAt == null || t.ExpiredAt > expiredCutoffUtc)
                        && t.PaymentItems.Any(pi => targetChargeIds.Contains(pi.ChargeId)))
            .OrderByDescending(t => t.CreatedAt)
            .ToListAsync(cancellationToken);

        if (overlappingActiveTxs.Count > 0)
        {
            var activeTx = overlappingActiveTxs[0];
            var activeChargeIds = activeTx.PaymentItems.Select(pi => pi.ChargeId).ToHashSet();
            var activeExpiredAtUtc = activeTx.ExpiredAt.HasValue
                ? DateTime.SpecifyKind(activeTx.ExpiredAt.Value, DateTimeKind.Utc)
                : (DateTime?)null;

            var remainingSeconds = activeExpiredAtUtc.HasValue
                ? (activeExpiredAtUtc.Value - nowUtc).TotalSeconds
                : 0;

            if (activeChargeIds.SetEquals(targetChargeIds) &&
                activeTx.TotalAmount == totalAmount &&
                activeExpiredAtUtc.HasValue &&
                remainingSeconds > ReuseThresholdSeconds)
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
                    activeExpiredAtUtc.Value);

                return new CreateVnpayPaymentResponse
                {
                    PaymentId = activeTx.Id,
                    TransactionCode = activeTx.TransactionCode,
                    TotalAmount = activeTx.TotalAmount,
                    ChargeCount = charges.Count,
                    ExpiredAt = activeExpiredAtUtc.Value,
                    PaymentUrl = reuseUrl
                };
            }

            if (remainingSeconds <= ReuseThresholdSeconds)
            {
                throw new BusinessException(
                    $"Giao dịch {activeTx.TransactionCode} sắp hoặc vừa hết hạn. Vui lòng chờ vài giây rồi thử lại.",
                    StatusCodes.Status409Conflict);
            }

            var minutesLeft = Math.Max(1, (int)Math.Ceiling(remainingSeconds / 60.0));
            throw new BusinessException(
                $"Một số khoản phí đang nằm trong giao dịch {activeTx.TransactionCode} chờ thanh toán (còn khoảng {minutesLeft} phút). Vui lòng hoàn tất giao dịch đang mở hoặc thử lại sau khi hết hạn.",
                StatusCodes.Status409Conflict);
        }

        var expireMinutes = _vnpayOptions.ExpireMinutes > 0 ? _vnpayOptions.ExpireMinutes : 5;
        var expiredAtUtc = DateTime.SpecifyKind(nowUtc.AddMinutes(expireMinutes), DateTimeKind.Utc);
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

    public async Task<CreateVnpayPaymentResponse> CreateVnpayCardRenewalPaymentAsync(
        Guid userId,
        string clientIp,
        string fallbackReturnUrl,
        CancellationToken cancellationToken = default)
    {
        EnsureVnpayConfigured();

        var memberId = await _context.LibraryMembers
            .AsNoTracking()
            .Where(m => m.UserId == userId)
            .Select(m => (Guid?)m.Id)
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new BusinessException("Không tìm thấy hồ sơ độc giả.", StatusCodes.Status404NotFound);

        var returnUrl = ResolveReturnUrl(fallbackReturnUrl);

        await using var dbTx = await _context.Database.BeginTransactionAsync(cancellationToken);

        // Khóa dòng độc giả đồng bộ với CreateVnpayChargePaymentAsync & ProcessVnpayCallbackAsync
        await _context.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT 1 FROM library_members WITH (UPDLOCK, ROWLOCK) WHERE id = {memberId}",
            cancellationToken);

        var card = await _context.LibraryCards
            .Where(c => c.MemberId == memberId)
            .OrderByDescending(c => c.IssuedAt)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new BusinessException("Bạn chưa có thẻ thư viện để gia hạn.", StatusCodes.Status404NotFound);

        if (card.Status == LibraryCardStatus.BLOCKED)
        {
            throw new BusinessException("Thẻ của bạn đang bị khóa do báo mất. Vui lòng liên hệ thủ thư để xử lý trước khi gia hạn.");
        }

        var nowUtc = DateTime.UtcNow;

        if (card.Status == LibraryCardStatus.ACTIVE && card.ExpiredAt.HasValue)
        {
            var cardExpiredUtc = DateTime.SpecifyKind(card.ExpiredAt.Value, DateTimeKind.Utc);
            if (cardExpiredUtc > nowUtc.AddDays(AccountService.CardRenewalWindowDays))
            {
                throw new BusinessException(
                    $"Thẻ chỉ được gia hạn khi đã hết hạn hoặc còn từ {AccountService.CardRenewalWindowDays} ngày trở xuống.");
            }
        }

        var renewalChargeType = await _context.ChargeTypes
            .AsNoTracking()
            .SingleOrDefaultAsync(ct => ct.Code == CardRenewalChargeTypeCode, cancellationToken)
            ?? throw new BusinessException("Hệ thống chưa cấu hình loại phí gia hạn thẻ (CARD_RENEWAL).", StatusCodes.Status500InternalServerError);

        var renewalFee = AccountService.CardRenewalFeeAmount;
        var expiredCutoffUtc = nowUtc.AddSeconds(-ExpiryGraceSeconds);

        await CancelExpiredPendingTransactionsAsync(memberId, expiredCutoffUtc, nowUtc, cancellationToken);

        // Tái sử dụng Charge gia hạn đang UNPAID nếu có, tránh tạo rác nhiều bản ghi
        var renewalCharge = await _context.Charges
            .Where(c => c.MemberId == memberId
                        && c.ChargeTypeId == renewalChargeType.Id
                        && c.Status == ChargeStatus.UNPAID)
            .OrderByDescending(c => c.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        if (renewalCharge is null)
        {
            renewalCharge = new Charge
            {
                Id = Guid.NewGuid(),
                MemberId = memberId,
                LoanItemId = null,
                ChargeTypeId = renewalChargeType.Id,
                Amount = renewalFee,
                Status = ChargeStatus.UNPAID,
                Description = $"Phí gia hạn thẻ thư viện {card.CardNumber} (12 tháng)",
                CreatedAt = nowUtc,
                UpdatedAt = nowUtc
            };
            _context.Charges.Add(renewalCharge);
        }

        // Kiểm tra giao dịch PENDING / PROCESSING còn hạn đang gắn với khoản gia hạn này
        var activeTx = await _context.PaymentTransactions
            .Include(t => t.PaymentItems)
            .Where(t => t.MemberId == memberId
                        && (t.Status == PaymentTransactionStatus.PENDING || t.Status == PaymentTransactionStatus.PROCESSING)
                        && (t.ExpiredAt == null || t.ExpiredAt > expiredCutoffUtc)
                        && t.PaymentItems.Any(pi => pi.ChargeId == renewalCharge.Id))
            .OrderByDescending(t => t.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        if (activeTx is not null)
        {
            var activeExpiredAtUtc = activeTx.ExpiredAt.HasValue
                ? DateTime.SpecifyKind(activeTx.ExpiredAt.Value, DateTimeKind.Utc)
                : (DateTime?)null;

            var remainingSeconds = activeExpiredAtUtc.HasValue
                ? (activeExpiredAtUtc.Value - nowUtc).TotalSeconds
                : 0;

            if (activeTx.PaymentItems.Count == 1 &&
                activeTx.TotalAmount == renewalCharge.Amount &&
                activeExpiredAtUtc.HasValue &&
                remainingSeconds > ReuseThresholdSeconds)
            {
                await _context.SaveChangesAsync(cancellationToken);
                await dbTx.CommitAsync(cancellationToken);

                var reuseOrderInfo = $"Gia han the thu vien {card.CardNumber} - Ma GD {activeTx.TransactionCode}";
                var reuseUrl = VnpayHelper.BuildPaymentUrl(
                    _vnpayOptions,
                    activeTx.TransactionCode,
                    activeTx.TotalAmount,
                    reuseOrderInfo,
                    clientIp,
                    returnUrl,
                    nowUtc,
                    activeExpiredAtUtc.Value);

                return new CreateVnpayPaymentResponse
                {
                    PaymentId = activeTx.Id,
                    TransactionCode = activeTx.TransactionCode,
                    TotalAmount = activeTx.TotalAmount,
                    ChargeCount = 1,
                    ExpiredAt = activeExpiredAtUtc.Value,
                    PaymentUrl = reuseUrl
                };
            }

            if (remainingSeconds <= ReuseThresholdSeconds)
            {
                throw new BusinessException(
                    $"Giao dịch gia hạn {activeTx.TransactionCode} sắp hoặc vừa hết hạn. Vui lòng chờ vài giây rồi thử lại.",
                    StatusCodes.Status409Conflict);
            }

            var minutesLeft = Math.Max(1, (int)Math.Ceiling(remainingSeconds / 60.0));
            throw new BusinessException(
                $"Khoản gia hạn thẻ đang nằm trong giao dịch {activeTx.TransactionCode} chờ thanh toán (còn khoảng {minutesLeft} phút). Vui lòng hoàn tất hoặc thử lại sau khi hết hạn.",
                StatusCodes.Status409Conflict);
        }

        var expireMinutes = _vnpayOptions.ExpireMinutes > 0 ? _vnpayOptions.ExpireMinutes : 5;
        var expiredAtUtc = DateTime.SpecifyKind(nowUtc.AddMinutes(expireMinutes), DateTimeKind.Utc);
        var txnCode = $"GH{nowUtc:yyyyMMddHHmmss}{Random.Shared.Next(1000, 9999)}";

        var transaction = new PaymentTransaction
        {
            Id = Guid.NewGuid(),
            MemberId = memberId,
            TransactionCode = txnCode,
            PaymentMethod = PaymentMethod.ONLINE_PAYMENT,
            Status = PaymentTransactionStatus.PENDING,
            TotalAmount = renewalCharge.Amount,
            ExpiredAt = expiredAtUtc,
            CreatedAt = nowUtc,
            UpdatedAt = nowUtc
        };

        transaction.PaymentItems.Add(new PaymentItem
        {
            Id = Guid.NewGuid(),
            PaymentId = transaction.Id,
            ChargeId = renewalCharge.Id,
            Amount = renewalCharge.Amount,
            CreatedAt = nowUtc
        });

        _context.PaymentTransactions.Add(transaction);
        await _context.SaveChangesAsync(cancellationToken);
        await dbTx.CommitAsync(cancellationToken);

        var orderInfo = $"Gia han the thu vien {card.CardNumber} - Ma GD {txnCode}";
        var paymentUrl = VnpayHelper.BuildPaymentUrl(
            _vnpayOptions,
            txnCode,
            renewalCharge.Amount,
            orderInfo,
            clientIp,
            returnUrl,
            nowUtc,
            expiredAtUtc);

        return new CreateVnpayPaymentResponse
        {
            PaymentId = transaction.Id,
            TransactionCode = txnCode,
            TotalAmount = renewalCharge.Amount,
            ChargeCount = 1,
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
            .Select(t => new
            {
                t.Id,
                t.MemberId,
                CardRegEmail = t.CardRegistration != null ? t.CardRegistration.Email : null
            })
            .SingleOrDefaultAsync(cancellationToken);

        if (txMeta is null)
        {
            return new VnpayCallbackResult("01", "Order not found", false, false, txnRef, null);
        }

        await using var dbTx = await _context.Database.BeginTransactionAsync(cancellationToken);

        if (txMeta.MemberId.HasValue)
        {
            // Luồng phí phạt & gia hạn thẻ: khóa theo độc giả
            await _context.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM library_members WITH (UPDLOCK, ROWLOCK) WHERE id = {txMeta.MemberId.Value}",
                cancellationToken);
        }
        else
        {
            // Luồng đăng ký thẻ: khóa chung card_reg:{email} với CardRegistrationService
            if (!string.IsNullOrWhiteSpace(txMeta.CardRegEmail))
            {
                var normalizedEmail = txMeta.CardRegEmail.Trim().ToLowerInvariant();
                var lockResultParam = new SqlParameter("@LockResult", SqlDbType.Int)
                {
                    Direction = ParameterDirection.Output
                };

                await _context.Database.ExecuteSqlRawAsync(
                    "EXEC @LockResult = sp_getapplock @Resource = @Resource, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 10000;",
                    [
                        lockResultParam,
                        new SqlParameter("@Resource", $"card_reg:{normalizedEmail}")
                    ],
                    cancellationToken);

                if ((int)(lockResultParam.Value ?? -999) < 0)
                {
                    _logger.LogWarning("VNPAY callback hết thời gian chờ khóa card_reg:{Email} cho giao dịch {TxnRef}.", normalizedEmail, txnRef);
                    return new VnpayCallbackResult("99", "Lock timeout", false, false, txnRef, null, true);
                }
            }

            await _context.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM payment_transactions WITH (UPDLOCK, ROWLOCK) WHERE id = {txMeta.Id}",
                cancellationToken);
        }

        var transaction = await _context.PaymentTransactions
            .Include(t => t.Member)
            .Include(t => t.PaymentItems)
                .ThenInclude(pi => pi.Charge)
                    .ThenInclude(c => c.ChargeType)
            .Include(t => t.CardRegistration)
            .SingleOrDefaultAsync(t => t.Id == txMeta.Id, cancellationToken);

        if (transaction is null)
        {
            return new VnpayCallbackResult("01", "Order not found", false, false, txnRef, null);
        }

        var isCardRegistration = transaction.CardRegistration is not null
                                 || (transaction.MemberId is null && transaction.PaymentItems.Count == 0);

        var isCardRenewal = !isCardRegistration
                            && transaction.PaymentItems.Count > 0
                            && transaction.PaymentItems.All(pi =>
                                string.Equals(pi.Charge.ChargeType?.Code, CardRenewalChargeTypeCode, StringComparison.OrdinalIgnoreCase));

        if (!long.TryParse(rawAmount, NumberStyles.Integer, CultureInfo.InvariantCulture, out var amountTimes100) ||
            amountTimes100 != (long)Math.Round(transaction.TotalAmount * 100m, MidpointRounding.AwayFromZero))
        {
            _logger.LogWarning("VNPAY sai số tiền cho {TxnRef}: nhận {Got}, kỳ vọng {Expected}",
                txnRef, rawAmount, transaction.TotalAmount * 100m);
            return new VnpayCallbackResult("04", "Invalid amount", false, false, txnRef, transaction.TotalAmount, isCardRegistration, isCardRenewal);
        }

        // Idempotency: giao dịch đã được xác nhận thành công trước đó
        if (transaction.Status == PaymentTransactionStatus.PAID)
        {
            return new VnpayCallbackResult("02", "Order already confirmed", true, false, txnRef, transaction.TotalAmount, isCardRegistration, isCardRenewal);
        }

        var nowUtc = DateTime.UtcNow;
        var isSuccess = responseCode == "00" &&
                        (string.IsNullOrEmpty(transactionStatus) || transactionStatus == "00");

        if (isSuccess)
        {
            transaction.Status = PaymentTransactionStatus.PAID;
            transaction.UpdatedAt = nowUtc;

            LibraryCard? renewedCard = null;

            if (isCardRegistration)
            {
                if (transaction.CardRegistration is null)
                {
                    _logger.LogError(
                        "CẢNH BÁO THANH TOÁN TRÙNG / QUÁ HẠN ĐĂNG KÝ THẺ: Giao dịch {TxnRef} ({Amount:N0} VNĐ) thành công trên VNPAY nhưng hồ sơ đã chuyển sang mã giao dịch mới hơn. Cần đối soát hoàn tiền.",
                        txnRef, transaction.TotalAmount);
                }
                else
                {
                    var reg = transaction.CardRegistration;
                    if (reg.Status == CardRegistrationStatus.WAITING_FOR_INFORMATION)
                    {
                        reg.Status = CardRegistrationStatus.PENDING;
                        reg.SubmittedAt = nowUtc;
                        reg.UpdatedAt = nowUtc;
                    }
                    else
                    {
                        _logger.LogError(
                            "CẢNH BÁO THANH TOÁN TRÙNG ĐĂNG KÝ THẺ: Giao dịch {TxnRef} thành công nhưng hồ sơ {RegId} đang ở trạng thái {Status}. Cần kiểm tra hoàn tiền.",
                            txnRef, reg.Id, reg.Status);
                    }
                }
            }
            else
            {
                var nonUnpaidIds = transaction.PaymentItems
                    .Where(i => i.Charge.Status != ChargeStatus.UNPAID)
                    .Select(i => $"{i.ChargeId}({i.Charge.Status})")
                    .ToList();

                if (nonUnpaidIds.Count > 0)
                {
                    _logger.LogError(
                        "CẢNH BÁO THANH TOÁN TRÙNG / ĐÃ MIỄN PHẠT: Giao dịch {TxnRef} thành công trên VNPAY nhưng các khoản phí [{ChargeIds}] không còn ở trạng thái UNPAID. Cần kiểm tra hoàn tiền.",
                        txnRef, string.Join(", ", nonUnpaidIds));
                }

                var hasNewlyPaidRenewal = false;

                foreach (var item in transaction.PaymentItems)
                {
                    if (item.Charge.Status == ChargeStatus.UNPAID)
                    {
                        item.Charge.Status = ChargeStatus.PAID;
                        item.Charge.UpdatedAt = nowUtc;

                        if (string.Equals(item.Charge.ChargeType?.Code, CardRenewalChargeTypeCode, StringComparison.OrdinalIgnoreCase))
                        {
                            hasNewlyPaidRenewal = true;
                        }
                    }
                }

                if (hasNewlyPaidRenewal && transaction.MemberId.HasValue)
                {
                    renewedCard = await _context.LibraryCards
                        .Where(c => c.MemberId == transaction.MemberId.Value)
                        .OrderByDescending(c => c.IssuedAt)
                        .FirstOrDefaultAsync(cancellationToken);

                    if (renewedCard is not null && renewedCard.Status != LibraryCardStatus.BLOCKED)
                    {
                        var currentExpUtc = renewedCard.ExpiredAt.HasValue
                            ? DateTime.SpecifyKind(renewedCard.ExpiredAt.Value, DateTimeKind.Utc)
                            : nowUtc;

                        // Gia hạn sớm không mất ngày còn lại; gia hạn trễ tính từ thời điểm thanh toán
                        var baseDate = currentExpUtc > nowUtc ? currentExpUtc : nowUtc;
                        renewedCard.ExpiredAt = baseDate.AddYears(1);
                        renewedCard.Status = LibraryCardStatus.ACTIVE;
                        renewedCard.UpdatedAt = nowUtc;
                    }
                }
            }

            await _context.SaveChangesAsync(cancellationToken);
            await dbTx.CommitAsync(cancellationToken);

            if (!isCardRegistration && transaction.Member is not null)
            {
                try
                {
                    if (isCardRenewal && renewedCard is not null)
                    {
                        var newExpiryVn = renewedCard.ExpiredAt?.AddHours(7).ToString("dd/MM/yyyy") ?? "";
                        await _notificationService.SendToUsersAsync(
                            userIds: [transaction.Member.UserId],
                            title: $"Gia hạn thẻ thư viện {renewedCard.CardNumber} thành công",
                            message: $"Hệ thống đã ghi nhận khoản thanh toán **{transaction.TotalAmount:N0} VNĐ** (Mã GD: `{txnRef}`).\n\nThẻ thư viện **`{renewedCard.CardNumber}`** đã được gia hạn đến ngày **{newExpiryVn}**.",
                            notificationType: NotificationTypes.Card,
                            actionUrl: NotificationLinks.Account(NotificationLinks.AccountTabs.Card),
                            sendEmail: true,
                            cancellationToken: cancellationToken);
                    }
                    else
                    {
                        var renewalNote = renewedCard is not null
                            ? $"\n\nThẻ thư viện **`{renewedCard.CardNumber}`** cũng đã được tự động gia hạn đến ngày **{renewedCard.ExpiredAt?.AddHours(7).ToString("dd/MM/yyyy")}**."
                            : string.Empty;

                        await _notificationService.SendToUsersAsync(
                            userIds: [transaction.Member.UserId],
                            title: $"Thanh toán thành công giao dịch {txnRef}",
                            message: $"Hệ thống đã ghi nhận khoản thanh toán **{transaction.TotalAmount:N0} VNĐ** cho mã giao dịch `{txnRef}` ({transaction.PaymentItems.Count} khoản phí).\n\nCác khoản phí liên quan đã được gạch nợ trên tài khoản của bạn.{renewalNote}",
                            notificationType: NotificationTypes.Payment,
                            actionUrl: NotificationLinks.MyCharges(NotificationLinks.ChargeTabs.Paid),
                            sendEmail: true,
                            cancellationToken: cancellationToken);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Gửi thông báo thanh toán thất bại cho giao dịch {TxnRef}.", txnRef);
                }
            }

            return new VnpayCallbackResult("00", "Confirm Success", true, false, txnRef, transaction.TotalAmount, isCardRegistration, isCardRenewal);
        }

        var isCancelled = responseCode == "24";
        if (transaction.Status is PaymentTransactionStatus.PENDING or PaymentTransactionStatus.PROCESSING)
        {
            transaction.Status = isCancelled
                ? PaymentTransactionStatus.CANCELLED
                : PaymentTransactionStatus.FAILED;
            transaction.UpdatedAt = nowUtc;

            await _context.SaveChangesAsync(cancellationToken);
            await dbTx.CommitAsync(cancellationToken);
        }

        return new VnpayCallbackResult("00", "Confirm Success", false, isCancelled, txnRef, transaction.TotalAmount, isCardRegistration, isCardRenewal);
    }

    private void EnsureVnpayConfigured()
    {
        if (string.IsNullOrWhiteSpace(_vnpayOptions.TmnCode) ||
            string.IsNullOrWhiteSpace(_vnpayOptions.HashSecret))
        {
            throw new BusinessException("Hệ thống chưa cấu hình thông tin cổng thanh toán VNPAY.", StatusCodes.Status503ServiceUnavailable);
        }
    }

    private string ResolveReturnUrl(string fallbackReturnUrl)
    {
        return !string.IsNullOrWhiteSpace(_vnpayOptions.ReturnUrl)
               && !_vnpayOptions.ReturnUrl.Contains("YOUR_PUBLIC_DOMAIN", StringComparison.OrdinalIgnoreCase)
            ? _vnpayOptions.ReturnUrl.Trim()
            : fallbackReturnUrl;
    }

    private async Task CancelExpiredPendingTransactionsAsync(
        Guid memberId,
        DateTime expiredCutoffUtc,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        var expiredPending = await _context.PaymentTransactions
            .Where(t => t.MemberId == memberId
                        && t.Status == PaymentTransactionStatus.PENDING
                        && t.ExpiredAt != null
                        && t.ExpiredAt <= expiredCutoffUtc)
            .ToListAsync(cancellationToken);

        foreach (var oldTx in expiredPending)
        {
            oldTx.Status = PaymentTransactionStatus.CANCELLED;
            oldTx.UpdatedAt = nowUtc;
        }
    }

    public async Task<PaymentStatusResponse> GetPaymentStatusAsync(
    Guid userId,
    string transactionCode,
    CancellationToken cancellationToken = default)
{
    var cleanCode = (transactionCode ?? string.Empty).Trim();
    if (string.IsNullOrWhiteSpace(cleanCode))
    {
        throw new BusinessException("Mã giao dịch không hợp lệ.", StatusCodes.Status400BadRequest);
    }

    var memberId = await _context.LibraryMembers
        .AsNoTracking()
        .Where(m => m.UserId == userId)
        .Select(m => (Guid?)m.Id)
        .SingleOrDefaultAsync(cancellationToken)
        ?? throw new BusinessException("Không tìm thấy hồ sơ độc giả.", StatusCodes.Status404NotFound);

    var tx = await _context.PaymentTransactions
        .AsNoTracking()
        .Where(t => t.TransactionCode == cleanCode && t.MemberId == memberId)
        .Select(t => new
        {
            t.TransactionCode,
            t.Status,
            t.TotalAmount,
            t.ExpiredAt
        })
        .SingleOrDefaultAsync(cancellationToken)
        ?? throw new BusinessException("Không tìm thấy giao dịch thanh toán.", StatusCodes.Status404NotFound);

    var expiredAtUtc = tx.ExpiredAt.HasValue
        ? DateTime.SpecifyKind(tx.ExpiredAt.Value, DateTimeKind.Utc)
        : (DateTime?)null;

    var isExpired = tx.Status == PaymentTransactionStatus.PENDING
                    && expiredAtUtc.HasValue
                    && expiredAtUtc.Value <= DateTime.UtcNow;

    return new PaymentStatusResponse
    {
        TransactionCode = tx.TransactionCode,
        Status = tx.Status.ToString(),
        TotalAmount = tx.TotalAmount,
        ExpiredAt = expiredAtUtc,
        IsPaid = tx.Status == PaymentTransactionStatus.PAID,
        IsCancelled = tx.Status == PaymentTransactionStatus.CANCELLED,
        IsFailed = tx.Status == PaymentTransactionStatus.FAILED,
        IsExpired = isExpired
    };
}
}