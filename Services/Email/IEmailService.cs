namespace WebsiteQuanLyThuVien.Services.Email;

public interface IEmailService
{
    Task SendOtpEmailAsync(string toEmail, string otpCode, int expireMinutes, CancellationToken cancellationToken = default);
    Task SendResubmitLinkEmailAsync(string toEmail, string? rejectionReason, string resubmitUrl, int expireDays, CancellationToken cancellationToken = default);
    Task SendNotificationBatchEmailAsync(IReadOnlyList<string> toEmails, string title, string message, string? targetUrl = null, CancellationToken cancellationToken = default);
}