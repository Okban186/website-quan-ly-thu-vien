namespace WebsiteQuanLyThuVien.DTOs.Responses;

public class CreateVnpayPaymentResponse
{
    public Guid PaymentId { get; set; }
    public string TransactionCode { get; set; } = string.Empty;
    public decimal TotalAmount { get; set; }
    public int ChargeCount { get; set; }
    public DateTime ExpiredAt { get; set; }
    public string PaymentUrl { get; set; } = string.Empty;
}

public record VnpayCallbackResult(
    string RspCode,
    string Message,
    bool IsSuccess,
    bool IsCancelled,
    string? TransactionCode,
    decimal? TotalAmount,
    bool IsCardRegistration = false,
    bool IsCardRenewal = false);

public class PaymentStatusResponse
{
    public string TransactionCode { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public decimal TotalAmount { get; set; }
    public DateTime? ExpiredAt { get; set; }
    public bool IsPaid { get; set; }
    public bool IsCancelled { get; set; }
    public bool IsFailed { get; set; }
    public bool IsExpired { get; set; }
}