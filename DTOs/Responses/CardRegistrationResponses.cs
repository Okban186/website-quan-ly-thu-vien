namespace WebsiteQuanLyThuVien.DTOs.Responses;

public class SendOtpResponse
{
    public string Message { get; set; } = string.Empty;
    public int CooldownSeconds { get; set; }
    public int ExpireMinutes { get; set; }
}

public class SubmitCardRegistrationResponse
{
    public Guid RegistrationId { get; set; }
    public Guid PaymentId { get; set; }
    public string TransactionCode { get; set; } = string.Empty;
    public decimal AnnualFee { get; set; }
    public decimal CardFee { get; set; }
    public decimal TotalAmount { get; set; }
    public DateTime ExpiredAt { get; set; }
    public string PaymentUrl { get; set; } = string.Empty;
}

public class CardRegistrationResubmitInfoResponse
{
    public Guid RegistrationId { get; set; }
    public string FullName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public string IdDocumentNumber { get; set; } = string.Empty;
    public string? RejectionReason { get; set; }
    public string? AvatarUrl { get; set; }
    public string? IdFrontUrl { get; set; }
    public string? IdBackUrl { get; set; }
}

public class CardRegistrationDraftDto
{
    public string FullName { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public string IdDocumentNumber { get; set; } = string.Empty;
    public string? AvatarUrl { get; set; }
    public string? IdFrontUrl { get; set; }
    public string? IdBackUrl { get; set; }
}

public class VerifyOtpResponse
{
    public string EmailVerificationToken { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public DateTime ExpiresAt { get; set; }
    public string Mode { get; set; } = "NEW"; // "NEW" | "RESUBMIT"
    public string? RejectionReason { get; set; }
    public CardRegistrationDraftDto? Draft { get; set; }
}

public class CardRegistrationPaymentStatusResponse
{
    public string TransactionCode { get; set; } = string.Empty;
    public string PaymentStatus { get; set; } = string.Empty;
    public string RegistrationStatus { get; set; } = string.Empty;
    public DateTime? ExpiredAt { get; set; }
}