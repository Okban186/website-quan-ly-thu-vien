using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using WebsiteQuanLyThuVien.Data;
using WebsiteQuanLyThuVien.DTOs.Requests;
using WebsiteQuanLyThuVien.DTOs.Responses;
using WebsiteQuanLyThuVien.Enums;
using WebsiteQuanLyThuVien.Exceptions;
using WebsiteQuanLyThuVien.Models;
using WebsiteQuanLyThuVien.Models.Payment;
using WebsiteQuanLyThuVien.Services.Email;
using WebsiteQuanLyThuVien.Services.Payment;
using WebsiteQuanLyThuVien.Services.Storage;
using WebsiteQuanLyThuVien.Services.Uploads;

namespace WebsiteQuanLyThuVien.Services;

public partial class CardRegistrationService : ICardRegistrationService
{
    private const decimal AnnualFee = 50_000m;
    private const decimal CardFee = 50_000m;
    private const decimal TotalRegistrationFee = AnnualFee + CardFee;

    private const int ResubmitMaxDays = 30;

    private const int OtpExpireMinutes = 5;
    private const int OtpResendCooldownSeconds = 60;
    private const int OtpMaxAttempts = 5;
    private const int OtpMaxSendsPerHour = 3;
    private const int VerificationTokenExpireMinutes = 30;
    private const int MaxUnpaidAttemptsPer24Hours = 3;

    private readonly ApplicationDbContext _context;
    private readonly IMemoryCache _cache;
    private readonly IEmailService _emailService;
    private readonly IUploadSessionService _uploadSessionService;
    private readonly IFileStorageService _fileStorageService;
    private readonly VnpayOptions _vnpayOptions;

    public CardRegistrationService(
        ApplicationDbContext context,
        IMemoryCache cache,
        IEmailService emailService,
        IUploadSessionService uploadSessionService,
        IFileStorageService fileStorageService,
        IOptions<VnpayOptions> vnpayOptions)
    {
        _context = context;
        _cache = cache;
        _emailService = emailService;
        _uploadSessionService = uploadSessionService;
        _fileStorageService = fileStorageService;
        _vnpayOptions = vnpayOptions.Value;
    }

    public async Task<SendOtpResponse> SendOtpAsync(
        SendCardRegistrationOtpRequest request,
        CancellationToken cancellationToken = default)
    {
        var email = NormalizeEmail(request.Email);
        await EnsureEmailAvailableAsync(email, allowRejected: true, cancellationToken);

        var otpKey = $"card-reg:otp:{email}";
        var nowUtc = DateTime.UtcNow;

        if (_cache.TryGetValue<OtpCacheEntry>(otpKey, out var existing) && existing is not null)
        {
            if (existing.ResendAvailableAtUtc > nowUtc)
            {
                var waitSec = (int)Math.Ceiling((existing.ResendAvailableAtUtc - nowUtc).TotalSeconds);
                throw new BusinessException($"Vui lòng chờ {waitSec} giây trước khi yêu cầu gửi lại mã.", StatusCodes.Status429TooManyRequests);
            }
        }

        // Giới hạn tối đa 3 lần gửi OTP / giờ / email
        var sendCountKey = $"card-reg:otp-count:{email}";
        var sendCount = _cache.Get<int>(sendCountKey);
        if (sendCount >= OtpMaxSendsPerHour)
        {
            throw new BusinessException("Bạn đã yêu cầu gửi mã quá số lần cho phép trong 1 giờ. Vui lòng thử lại sau.", StatusCodes.Status429TooManyRequests);
        }

        var otpCode = RandomNumberGenerator.GetInt32(100000, 1000000).ToString();
        var entry = new OtpCacheEntry
        {
            OtpHash = ComputeSha256(otpCode),
            ExpiresAtUtc = nowUtc.AddMinutes(OtpExpireMinutes),
            ResendAvailableAtUtc = nowUtc.AddSeconds(OtpResendCooldownSeconds),
            Attempts = 0
        };

        _cache.Set(otpKey, entry, TimeSpan.FromMinutes(OtpExpireMinutes));
        _cache.Set(sendCountKey, sendCount + 1, TimeSpan.FromHours(1));

        await _emailService.SendOtpEmailAsync(email, otpCode, OtpExpireMinutes, cancellationToken);

        return new SendOtpResponse
        {
            Message = $"Mã xác thực 6 chữ số đã được gửi tới {email}.",
            CooldownSeconds = OtpResendCooldownSeconds,
            ExpireMinutes = OtpExpireMinutes
        };
    }

    public async Task<VerifyOtpResponse> VerifyOtpAsync(
     VerifyCardRegistrationOtpRequest request,
     CancellationToken cancellationToken = default)
    {
        var email = NormalizeEmail(request.Email);
        var otpCode = request.OtpCode.Trim();
        var otpKey = $"card-reg:otp:{email}";
        var nowUtc = DateTime.UtcNow;

        if (!_cache.TryGetValue<OtpCacheEntry>(otpKey, out var entry) || entry is null || entry.ExpiresAtUtc <= nowUtc)
        {
            throw new BusinessException("Mã xác thực đã hết hạn hoặc không tồn tại. Vui lòng yêu cầu gửi mã mới.");
        }

        if (entry.Attempts >= OtpMaxAttempts)
        {
            _cache.Remove(otpKey);
            throw new BusinessException("Bạn đã nhập sai mã quá nhiều lần. Vui lòng yêu cầu gửi mã mới.", StatusCodes.Status429TooManyRequests);
        }

        var inputHash = ComputeSha256(otpCode);
        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(entry.OtpHash),
                Encoding.UTF8.GetBytes(inputHash)))
        {
            entry.Attempts++;
            _cache.Set(otpKey, entry, entry.ExpiresAtUtc - nowUtc);
            throw new BusinessException($"Mã xác thực không chính xác (còn {OtpMaxAttempts - entry.Attempts} lần thử).");
        }

        _cache.Remove(otpKey);

        var activeTokenKey = $"card-reg:active-token:{email}";
        if (_cache.TryGetValue<string>(activeTokenKey, out var oldTokenHash) && !string.IsNullOrEmpty(oldTokenHash))
        {
            _cache.Remove($"card-reg:verified:{oldTokenHash}");
        }

        var verificationToken = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var newTokenHash = ComputeSha256(verificationToken);
        var expiresAtUtc = DateTime.SpecifyKind(nowUtc.AddMinutes(VerificationTokenExpireMinutes), DateTimeKind.Utc);

        _cache.Set($"card-reg:verified:{newTokenHash}", email, TimeSpan.FromMinutes(VerificationTokenExpireMinutes));
        _cache.Set(activeTokenKey, newTokenHash, TimeSpan.FromMinutes(VerificationTokenExpireMinutes));

        // 1. Ưu tiên kiểm tra hồ sơ REJECTED còn hạn 30 ngày -> mở chế độ RESUBMIT
        var rejectedReg = await _context.CardRegistrations
            .Include(r => r.AvatarFile)
            .Include(r => r.IdDocumentFrontFile)
            .Include(r => r.IdDocumentBackFile)
            .Where(r => r.Email != null
                        && r.Email.ToLower() == email
                        && r.Status == CardRegistrationStatus.REJECTED)
            .OrderByDescending(r => r.UpdatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        if (rejectedReg is not null)
        {
            var rejectedAt = DateTime.SpecifyKind(rejectedReg.ReviewedAt ?? rejectedReg.UpdatedAt, DateTimeKind.Utc);
            if (rejectedAt.AddDays(ResubmitMaxDays) <= nowUtc)
            {
                rejectedReg.Status = CardRegistrationStatus.EXPIRED;
                rejectedReg.UpdatedAt = nowUtc;
                await _context.SaveChangesAsync(cancellationToken);
                rejectedReg = null;
            }
        }

        if (rejectedReg is not null)
        {
            return new VerifyOtpResponse
            {
                EmailVerificationToken = verificationToken,
                Email = email,
                ExpiresAt = expiresAtUtc,
                Mode = "RESUBMIT",
                RejectionReason = rejectedReg.RejectionReason,
                Draft = await BuildDraftDtoAsync(rejectedReg)
            };
        }

        // 2. Nếu không có REJECTED -> kiểm tra bản nháp chưa thanh toán (WAITING_FOR_INFORMATION)
        var existingDraft = await _context.CardRegistrations
            .AsNoTracking()
            .Include(r => r.AvatarFile)
            .Include(r => r.IdDocumentFrontFile)
            .Include(r => r.IdDocumentBackFile)
            .Where(r => r.Email != null
                        && r.Email.ToLower() == email
                        && r.Status == CardRegistrationStatus.WAITING_FOR_INFORMATION)
            .OrderByDescending(r => r.UpdatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        return new VerifyOtpResponse
        {
            EmailVerificationToken = verificationToken,
            Email = email,
            ExpiresAt = expiresAtUtc,
            Mode = "NEW",
            Draft = existingDraft is not null ? await BuildDraftDtoAsync(existingDraft) : null
        };
    }

    private async Task<CardRegistrationDraftDto> BuildDraftDtoAsync(CardRegistration reg)
    {
        return new CardRegistrationDraftDto
        {
            FullName = reg.FullName ?? string.Empty,
            Phone = reg.Phone ?? string.Empty,
            IdDocumentNumber = reg.IdDocumentNumber ?? string.Empty,
            AvatarUrl = reg.AvatarFile is not null
                ? await _fileStorageService.CreatePresignedGetUrlAsync(reg.AvatarFile.ObjectKey, null)
                : null,
            IdFrontUrl = reg.IdDocumentFrontFile is not null
                ? await _fileStorageService.CreatePresignedGetUrlAsync(reg.IdDocumentFrontFile.ObjectKey, null)
                : null,
            IdBackUrl = reg.IdDocumentBackFile is not null
                ? await _fileStorageService.CreatePresignedGetUrlAsync(reg.IdDocumentBackFile.ObjectKey, null)
                : null
        };
    }

    public async Task<CardRegistrationPaymentStatusResponse> GetPaymentStatusAsync(string transactionCode, string emailVerificationToken, CancellationToken cancellationToken = default)
    {
        var verifiedEmail = ValidateEmailVerificationToken(emailVerificationToken);

        var reg = await _context.CardRegistrations
            .AsNoTracking()
            .Include(r => r.PaymentTransaction)
            .Where(r => r.Email != null
                        && r.Email.ToLower() == verifiedEmail
                        && r.PaymentTransaction != null
                        && r.PaymentTransaction.TransactionCode == transactionCode)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new BusinessException("Không tìm thấy giao dịch thanh toán.", StatusCodes.Status404NotFound);

        var tx = reg.PaymentTransaction!;
        var status = tx.Status.ToString();

        if (tx.Status == PaymentTransactionStatus.PENDING
            && tx.ExpiredAt.HasValue
            && tx.ExpiredAt.Value <= DateTime.UtcNow)
        {
            status = "EXPIRED";
        }

        return new CardRegistrationPaymentStatusResponse
        {
            TransactionCode = tx.TransactionCode,
            PaymentStatus = status,
            RegistrationStatus = reg.Status.ToString(),
            ExpiredAt = tx.ExpiredAt.HasValue
    ? DateTime.SpecifyKind(tx.ExpiredAt.Value, DateTimeKind.Utc)
    : null
        };
    }

    public async Task<CreateUploadSessionResponse> CreateUploadSessionAsync(
     CreateCardRegistrationUploadSessionRequest request,
     CancellationToken cancellationToken = default)
    {
        if (request.UploadType is not (UploadType.Avatar or UploadType.IdentityFront or UploadType.IdentityBack))
        {
            throw new BusinessException("Loại tệp tải lên không hợp lệ cho hồ sơ đăng ký thẻ.");
        }

        ValidateEmailVerificationToken(request.EmailVerificationToken);
        return await _uploadSessionService.CreateAsync(request.UploadType, userId: null, cardRegistrationId: null, cancellationToken);
    }

    public async Task ResubmitAsync(
        ResubmitCardRegistrationRequest request,
        CancellationToken cancellationToken = default)
    {
        var verifiedEmail = ValidateEmailVerificationToken(request.EmailVerificationToken);

        var reg = await _context.CardRegistrations
            .Where(r => r.Email != null
                        && r.Email.ToLower() == verifiedEmail
                        && r.Status == CardRegistrationStatus.REJECTED)
            .OrderByDescending(r => r.UpdatedAt)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new BusinessException("Không tìm thấy hồ sơ cần bổ sung cho email này.", StatusCodes.Status404NotFound);

        var nowUtc = DateTime.UtcNow;
        var rejectedAt = DateTime.SpecifyKind(reg.ReviewedAt ?? reg.UpdatedAt, DateTimeKind.Utc);
        if (rejectedAt.AddDays(ResubmitMaxDays) <= nowUtc)
        {
            reg.Status = CardRegistrationStatus.EXPIRED;
            reg.UpdatedAt = nowUtc;
            await _context.SaveChangesAsync(cancellationToken);
            throw new BusinessException("Hồ sơ đã quá hạn bổ sung 30 ngày và bị hủy. Vui lòng đăng ký thẻ mới.");
        }

        var fullName = request.FullName.Trim();
        var phone = request.Phone.Trim();
        var idNumber = request.IdDocumentNumber.Trim();

        ValidatePersonalInfo(fullName, phone, idNumber);
        await EnsureIdNumberAvailableAsync(idNumber, excludeRegistrationId: reg.Id, cancellationToken);

        if (request.AvatarUploadSessionId.HasValue)
            reg.AvatarFileId = await _uploadSessionService.CompleteAsync(request.AvatarUploadSessionId.Value, cancellationToken);

        if (request.IdFrontUploadSessionId.HasValue)
            reg.IdDocumentFrontFileId = await _uploadSessionService.CompleteAsync(request.IdFrontUploadSessionId.Value, cancellationToken);

        if (request.IdBackUploadSessionId.HasValue)
            reg.IdDocumentBackFileId = await _uploadSessionService.CompleteAsync(request.IdBackUploadSessionId.Value, cancellationToken);

        reg.FullName = fullName;
        reg.Phone = phone;
        reg.IdDocumentNumber = idNumber;
        reg.Status = CardRegistrationStatus.PENDING;
        reg.SubmittedAt = nowUtc;
        reg.RejectionReason = null;
        reg.UpdatedAt = nowUtc;

        await _context.SaveChangesAsync(cancellationToken);
    }
    public async Task<SubmitCardRegistrationResponse> SubmitAndCreatePaymentAsync(
        SubmitCardRegistrationRequest request,
        string clientIp,
        string fallbackReturnUrl,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_vnpayOptions.TmnCode) ||
            string.IsNullOrWhiteSpace(_vnpayOptions.HashSecret))
        {
            throw new BusinessException("Hệ thống chưa cấu hình cổng thanh toán VNPAY.", StatusCodes.Status503ServiceUnavailable);
        }

        var verifiedEmail = ValidateEmailVerificationToken(request.EmailVerificationToken);
        var email = NormalizeEmail(request.Email);
        if (!string.Equals(verifiedEmail, email, StringComparison.OrdinalIgnoreCase))
        {
            throw new BusinessException("Email đăng ký không khớp với email đã xác thực OTP.");
        }

        var fullName = request.FullName.Trim();
        var phone = request.Phone.Trim();
        var idNumber = request.IdDocumentNumber.Trim();

        ValidatePersonalInfo(fullName, phone, idNumber);
        await EnsureEmailAvailableAsync(email, allowRejected: false, cancellationToken);
        await EnsureIdNumberAvailableAsync(idNumber, excludeRegistrationId: null, cancellationToken);

        var returnUrl = !string.IsNullOrWhiteSpace(_vnpayOptions.ReturnUrl)
                        && !_vnpayOptions.ReturnUrl.Contains("YOUR_PUBLIC_DOMAIN", StringComparison.OrdinalIgnoreCase)
            ? _vnpayOptions.ReturnUrl.Trim()
            : fallbackReturnUrl;

        var nowUtc = DateTime.UtcNow;

        await using var dbTx = await _context.Database.BeginTransactionAsync(cancellationToken);

        // Khóa theo thứ tự cố định (CCCD -> Email) để chống race condition cả 2 chiều và tránh deadlock
        await _context.Database.ExecuteSqlInterpolatedAsync(
            $"EXEC sp_getapplock @Resource = {$"card_reg_cccd:{idNumber}"}, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 10000;",
            cancellationToken);
        await _context.Database.ExecuteSqlInterpolatedAsync(
            $"EXEC sp_getapplock @Resource = {$"card_reg:{email}"}, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 10000;",
            cancellationToken);

        // 1. Lấy bản nháp của chính email này (bỏ luôn query existingDraft thừa bên ngoài)
        var existingReg = await _context.CardRegistrations
            .Include(r => r.PaymentTransaction)
            .Where(r => r.Status == CardRegistrationStatus.WAITING_FOR_INFORMATION
                        && r.Email != null
                        && r.Email.ToLower() == email)
            .OrderByDescending(r => r.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        // 2. Chặn email khác đang giữ giao dịch VNPay còn hạn cho cùng số CCCD
        var cccdLockedByOtherEmail = await _context.CardRegistrations
            .AsNoTracking()
            .AnyAsync(r => r.Status == CardRegistrationStatus.WAITING_FOR_INFORMATION
                           && r.IdDocumentNumber == idNumber
                           && (r.Email == null || r.Email.ToLower() != email)
                           && r.PaymentTransaction != null
                           && r.PaymentTransaction.Status == PaymentTransactionStatus.PENDING
                           && r.PaymentTransaction.ExpiredAt > nowUtc,
                      cancellationToken);

        if (cccdLockedByOtherEmail)
        {
            throw new BusinessException(
                "Số CCCD này đang trong một phiên thanh toán đăng ký thẻ khác. Vui lòng thử lại sau khi giao dịch đó hết hạn.",
                StatusCodes.Status409Conflict);
        }

        // 3. Kiểm tra giao dịch PENDING cũ (chỉ cho tạo mã mới khi đã quá hạn + 10s trừ hao lệch giờ VNPay)
        var oldPayment = existingReg?.PaymentTransaction;
        var oldExpiredAtUtc = oldPayment?.ExpiredAt.HasValue == true
            ? DateTime.SpecifyKind(oldPayment.ExpiredAt.Value, DateTimeKind.Utc)
            : (DateTime?)null;

        var hasActivePendingPayment = oldPayment is not null
            && oldPayment.Status == PaymentTransactionStatus.PENDING
            && oldExpiredAtUtc.HasValue
            && oldExpiredAtUtc.Value.AddSeconds(10) > nowUtc;

        // Kiểm tra hạn mức tạo mã mới 24h TRƯỚC khi CompleteAsync ảnh (chỉ check khi sắp tạo mã mới)
        var emailAttemptKey = $"card-reg:pay-attempts:email:{email}";
        var cccdAttemptKey = $"card-reg:pay-attempts:cccd:{idNumber}";
        var emailAttempts = _cache.Get<int>(emailAttemptKey);
        var cccdAttempts = _cache.Get<int>(cccdAttemptKey);

        if (!hasActivePendingPayment &&
            (emailAttempts >= MaxUnpaidAttemptsPer24Hours || cccdAttempts >= MaxUnpaidAttemptsPer24Hours))
        {
            throw new BusinessException(
                "Bạn đã tạo quá nhiều yêu cầu thanh toán đăng ký thẻ chưa hoàn tất trong 24 giờ qua. Vui lòng thử lại sau.",
                StatusCodes.Status429TooManyRequests);
        }

        // 4. Đủ điều kiện rồi mới kiểm tra & chốt 3 file ảnh (tránh mất UploadSession khi bị chặn 409/429)
        var avatarFileId = request.AvatarUploadSessionId.HasValue
            ? await _uploadSessionService.CompleteAsync(request.AvatarUploadSessionId.Value, cancellationToken)
            : existingReg?.AvatarFileId
              ?? throw new BusinessException("Vui lòng tải ảnh thẻ 3x4.");

        var idFrontFileId = request.IdFrontUploadSessionId.HasValue
            ? await _uploadSessionService.CompleteAsync(request.IdFrontUploadSessionId.Value, cancellationToken)
            : existingReg?.IdDocumentFrontFileId
              ?? throw new BusinessException("Vui lòng tải ảnh CCCD mặt trước.");

        var idBackFileId = request.IdBackUploadSessionId.HasValue
            ? await _uploadSessionService.CompleteAsync(request.IdBackUploadSessionId.Value, cancellationToken)
            : existingReg?.IdDocumentBackFileId
              ?? throw new BusinessException("Vui lòng tải ảnh CCCD mặt sau.");

        // 5. Nếu đang có giao dịch PENDING còn hạn -> tái sử dụng đúng mã cũ (và giữ nguyên ExpiredAt Kind=Utc)
        if (existingReg is not null && hasActivePendingPayment)
        {
            existingReg.FullName = fullName;
            existingReg.Email = email;
            existingReg.Phone = phone;
            existingReg.IdDocumentNumber = idNumber;
            existingReg.AvatarFileId = avatarFileId;
            existingReg.IdDocumentFrontFileId = idFrontFileId;
            existingReg.IdDocumentBackFileId = idBackFileId;
            existingReg.UpdatedAt = nowUtc;

            await _context.SaveChangesAsync(cancellationToken);
            await dbTx.CommitAsync(cancellationToken);

            var reuseOrderInfo = $"Dang ky the thu vien - Ma GD {oldPayment!.TransactionCode}";
            var reuseUrl = VnpayHelper.BuildPaymentUrl(
                _vnpayOptions, oldPayment.TransactionCode, oldPayment.TotalAmount,
                reuseOrderInfo, clientIp, returnUrl, nowUtc, oldExpiredAtUtc!.Value);

            return new SubmitCardRegistrationResponse
            {
                RegistrationId = existingReg.Id,
                PaymentId = oldPayment.Id,
                TransactionCode = oldPayment.TransactionCode,
                AnnualFee = AnnualFee,
                CardFee = CardFee,
                TotalAmount = oldPayment.TotalAmount,
                ExpiredAt = oldExpiredAtUtc.Value, // Đã SpecifyKind Utc -> JSON có 'Z', đồng hồ đếm đúng
                PaymentUrl = reuseUrl
            };
        }

        // 6. Giao dịch cũ đã quá hạn hoàn toàn -> đóng sang CANCELLED trước khi tạo mã mới
        if (oldPayment is not null && oldPayment.Status == PaymentTransactionStatus.PENDING)
        {
            oldPayment.Status = PaymentTransactionStatus.CANCELLED;
            oldPayment.UpdatedAt = nowUtc;
        }

        var expireMinutes = _vnpayOptions.ExpireMinutes > 0 ? _vnpayOptions.ExpireMinutes : 5;
        var expiredAtUtc = DateTime.SpecifyKind(nowUtc.AddMinutes(expireMinutes), DateTimeKind.Utc);
        var txnCode = $"DKT{nowUtc:yyyyMMddHHmmss}{Random.Shared.Next(1000, 9999)}";

        var paymentTx = new PaymentTransaction
        {
            Id = Guid.NewGuid(),
            MemberId = null,
            TransactionCode = txnCode,
            PaymentMethod = PaymentMethod.ONLINE_PAYMENT,
            Status = PaymentTransactionStatus.PENDING,
            TotalAmount = TotalRegistrationFee,
            ExpiredAt = expiredAtUtc,
            CreatedAt = nowUtc,
            UpdatedAt = nowUtc
        };
        _context.PaymentTransactions.Add(paymentTx);

        if (existingReg is null)
        {
            existingReg = new CardRegistration
            {
                Id = Guid.NewGuid(),
                UserId = null,
                PaymentTransactionId = paymentTx.Id,
                FullName = fullName,
                Email = email,
                Phone = phone,
                IdDocumentNumber = idNumber,
                AvatarFileId = avatarFileId,
                IdDocumentFrontFileId = idFrontFileId,
                IdDocumentBackFileId = idBackFileId,
                Status = CardRegistrationStatus.WAITING_FOR_INFORMATION,
                CreatedAt = nowUtc,
                UpdatedAt = nowUtc
            };
            _context.CardRegistrations.Add(existingReg);
        }
        else
        {
            existingReg.FullName = fullName;
            existingReg.Email = email;
            existingReg.Phone = phone;
            existingReg.IdDocumentNumber = idNumber;
            existingReg.AvatarFileId = avatarFileId;
            existingReg.IdDocumentFrontFileId = idFrontFileId;
            existingReg.IdDocumentBackFileId = idBackFileId;
            existingReg.PaymentTransactionId = paymentTx.Id;
            existingReg.UpdatedAt = nowUtc;
        }

        await _context.SaveChangesAsync(cancellationToken);
        await dbTx.CommitAsync(cancellationToken);

        // Ghi nhận lượt tạo giao dịch sau khi commit thành công
        _cache.Set(emailAttemptKey, emailAttempts + 1, TimeSpan.FromHours(24));
        _cache.Set(cccdAttemptKey, cccdAttempts + 1, TimeSpan.FromHours(24));

        var orderInfo = $"Dang ky the thu vien - Ma GD {txnCode}";
        var paymentUrl = VnpayHelper.BuildPaymentUrl(
            _vnpayOptions, txnCode, TotalRegistrationFee,
            orderInfo, clientIp, returnUrl, nowUtc, expiredAtUtc);

        return new SubmitCardRegistrationResponse
        {
            RegistrationId = existingReg.Id,
            PaymentId = paymentTx.Id,
            TransactionCode = txnCode,
            AnnualFee = AnnualFee,
            CardFee = CardFee,
            TotalAmount = TotalRegistrationFee,
            ExpiredAt = expiredAtUtc,
            PaymentUrl = paymentUrl
        };
    }

    private string ValidateEmailVerificationToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token))
            throw new BusinessException("Phiên xác thực email không hợp lệ.", StatusCodes.Status401Unauthorized);

        var cacheKey = $"card-reg:verified:{ComputeSha256(token.Trim())}";
        if (!_cache.TryGetValue<string>(cacheKey, out var verifiedEmail) || string.IsNullOrWhiteSpace(verifiedEmail))
            throw new BusinessException("Phiên xác thực email đã hết hạn. Vui lòng xác thực lại mã OTP.", StatusCodes.Status401Unauthorized);

        return verifiedEmail;
    }


    private async Task EnsureEmailAvailableAsync(string email, bool allowRejected, CancellationToken cancellationToken)
    {
        var userExists = await _context.Users.AsNoTracking()
            .AnyAsync(u => u.Email.ToLower() == email, cancellationToken);
        if (userExists)
            throw new BusinessException("Địa chỉ email này đã được đăng ký tài khoản trên hệ thống.");

        var activeReg = await _context.CardRegistrations
            .Where(r => r.Email != null && r.Email.ToLower() == email
                        && (r.Status == CardRegistrationStatus.PENDING
                            || r.Status == CardRegistrationStatus.APPROVED
                            || r.Status == CardRegistrationStatus.REJECTED))
            .OrderByDescending(r => r.UpdatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        if (activeReg is null) return;

        if (activeReg.Status is CardRegistrationStatus.PENDING or CardRegistrationStatus.APPROVED)
        {
            throw new BusinessException("Email này đang có hồ sơ đăng ký thẻ chờ duyệt hoặc đã được phê duyệt.");
        }

        var nowUtc = DateTime.UtcNow;
        var rejectedAt = DateTime.SpecifyKind(activeReg.ReviewedAt ?? activeReg.UpdatedAt, DateTimeKind.Utc);
        if (rejectedAt.AddDays(ResubmitMaxDays) <= nowUtc)
        {
            activeReg.Status = CardRegistrationStatus.EXPIRED;
            activeReg.UpdatedAt = nowUtc;
            await _context.SaveChangesAsync(cancellationToken);
            return;
        }

        // Nếu đang ở bước gửi OTP -> cho phép đi tiếp để vào chế độ RESUBMIT
        if (allowRejected) return;

        var daysLeft = Math.Max(1, (int)Math.Ceiling((rejectedAt.AddDays(ResubmitMaxDays) - nowUtc).TotalDays));
        throw new BusinessException(
            $"Email này đã thanh toán lệ phí và đang có hồ sơ cần bổ sung (còn {daysLeft} ngày). Vui lòng gửi lại hồ sơ thay vì thanh toán mới.");
    }
    private async Task EnsureIdNumberAvailableAsync(string idNumber, Guid? excludeRegistrationId, CancellationToken cancellationToken)
    {
        var userExists = await _context.Users.AsNoTracking()
            .AnyAsync(u => u.CitizenId == idNumber, cancellationToken);
        if (userExists)
            throw new BusinessException("Số CCCD này đã được đăng ký trên hệ thống.");

        var activeReg = await _context.CardRegistrations
            .Where(r => r.IdDocumentNumber == idNumber
                        && (!excludeRegistrationId.HasValue || r.Id != excludeRegistrationId.Value)
                        && (r.Status == CardRegistrationStatus.PENDING
                            || r.Status == CardRegistrationStatus.APPROVED
                            || r.Status == CardRegistrationStatus.REJECTED))
            .OrderByDescending(r => r.UpdatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        if (activeReg is null) return;

        if (activeReg.Status is CardRegistrationStatus.PENDING or CardRegistrationStatus.APPROVED)
        {
            throw new BusinessException("Số CCCD này đang thuộc một hồ sơ đăng ký thẻ chờ duyệt hoặc đã được phê duyệt.");
        }

        var nowUtc = DateTime.UtcNow;
        var rejectedAt = activeReg.ReviewedAt ?? activeReg.UpdatedAt;
        if (rejectedAt.AddDays(ResubmitMaxDays) <= nowUtc)
        {
            activeReg.Status = CardRegistrationStatus.EXPIRED;
            activeReg.RegistrationTokenRevokedAt = nowUtc;
            activeReg.UpdatedAt = nowUtc;
            await _context.SaveChangesAsync(cancellationToken);
            return;
        }

        throw new BusinessException("Số CCCD này đang có hồ sơ bị từ chối chờ bổ sung thông tin. Vui lòng cập nhật qua liên kết trong email.");
    }



    private static void ValidatePersonalInfo(string fullName, string phone, string idNumber)
    {
        if (fullName.Length < 2)
            throw new BusinessException("Họ và tên không hợp lệ.");

        if (!PhoneRegex().IsMatch(phone))
            throw new BusinessException("Số điện thoại không đúng định dạng Việt Nam (10 chữ số, bắt đầu bằng 0).");

        if (!CccdRegex().IsMatch(idNumber))
            throw new BusinessException("Số CCCD phải gồm đúng 12 chữ số.");
    }

    private static string NormalizeEmail(string email) => email.Trim().ToLowerInvariant();

    private static string ComputeSha256(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexStringLower(bytes);
    }

    [GeneratedRegex(@"^0\d{9}$")]
    private static partial Regex PhoneRegex();

    [GeneratedRegex(@"^\d{12}$")]
    private static partial Regex CccdRegex();

    private sealed class OtpCacheEntry
    {
        public string OtpHash { get; set; } = string.Empty;
        public DateTime ExpiresAtUtc { get; set; }
        public DateTime ResendAvailableAtUtc { get; set; }
        public int Attempts { get; set; }
    }
}

