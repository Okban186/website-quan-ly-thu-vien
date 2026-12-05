using System.Net;
using System.Net.Mail;
using Microsoft.Extensions.Options;
using WebsiteQuanLyThuVien.Common;
using WebsiteQuanLyThuVien.Models.Email;

namespace WebsiteQuanLyThuVien.Services.Email;

public class SmtpEmailService : IEmailService
{
    private readonly SmtpOptions _options;
    private readonly ILogger<SmtpEmailService> _logger;

    public SmtpEmailService(IOptions<SmtpOptions> options, ILogger<SmtpEmailService> logger)
    {
        _options = options.Value;
        _logger = logger;
    }

    public async Task SendOtpEmailAsync(
        string toEmail,
        string otpCode,
        int expireMinutes,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_options.Username) || string.IsNullOrWhiteSpace(_options.Password))
        {
            _logger.LogWarning(
                "[DEV OTP] Chưa cấu hình SMTP. Mã OTP cho {Email} là: {OtpCode} (hiệu lực {Minutes} phút)",
                toEmail, otpCode, expireMinutes);
            return;
        }

        var fromAddress = string.IsNullOrWhiteSpace(_options.FromEmail) ? _options.Username : _options.FromEmail;
        using var message = new MailMessage
        {
            From = new MailAddress(fromAddress, _options.FromName),
            Subject = $"[Thư viện] Mã xác thực đăng ký thẻ: {otpCode}",
            IsBodyHtml = true,
            Body = $"""
                <div style="font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, sans-serif; max-width: 480px; margin: 0 auto; padding: 24px; border: 1px solid #e2e8f0; border-radius: 12px; color: #0f172a;">
                    <h2 style="margin: 0 0 12px; font-size: 18px; color: #1e3a5f;">Xác thực email đăng ký thẻ thư viện</h2>
                    <p style="font-size: 14px; color: #475569; line-height: 1.5;">
                        Vui lòng nhập mã xác thực bên dưới để tiếp tục điền hồ sơ đăng ký thẻ độc giả:
                    </p>
                    <div style="margin: 20px 0; padding: 14px; background: #f8fafc; border: 1px dashed #94a3b8; border-radius: 10px; text-align: center; font-size: 28px; font-weight: 700; letter-spacing: 6px; color: #1e3a5f;">
                        {otpCode}
                    </div>
                    <p style="font-size: 12px; color: #64748b;">
                        Mã có hiệu lực trong <strong>{expireMinutes} phút</strong>. Không chia sẻ mã này cho bất kỳ ai.
                    </p>
                </div>
                """
        };
        message.To.Add(toEmail);

        using var client = new SmtpClient(_options.Host, _options.Port)
        {
            Credentials = new NetworkCredential(_options.Username, _options.Password),
            EnableSsl = _options.EnableSsl
        };

        await client.SendMailAsync(message, cancellationToken);
    }

    public async Task SendResubmitLinkEmailAsync(
    string toEmail,
    string? rejectionReason,
    string resubmitUrl,
    int expireDays,
    CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_options.Username) || string.IsNullOrWhiteSpace(_options.Password))
        {
            _logger.LogWarning(
                "[DEV RESUBMIT] Chưa cấu hình SMTP. Link bổ sung hồ sơ cho {Email} (hạn {Days} ngày): {Url} | Lý do: {Reason}",
                toEmail, expireDays, resubmitUrl, rejectionReason ?? "Không có");
            return;
        }

        var safeReason = WebUtility.HtmlEncode(
            string.IsNullOrWhiteSpace(rejectionReason)
                ? "Hồ sơ cần được kiểm tra và bổ sung lại thông tin."
                : rejectionReason);
        var safeUrl = WebUtility.HtmlEncode(resubmitUrl);

        var fromAddress = string.IsNullOrWhiteSpace(_options.FromEmail) ? _options.Username : _options.FromEmail;
        using var message = new MailMessage
        {
            From = new MailAddress(fromAddress, _options.FromName),
            Subject = "[Thư viện] Yêu cầu bổ sung hồ sơ đăng ký thẻ",
            IsBodyHtml = true,
            Body = $"""
            <div style="font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, sans-serif; max-width: 520px; margin: 0 auto; padding: 24px; border: 1px solid #e2e8f0; border-radius: 12px; color: #0f172a;">
                <h2 style="margin: 0 0 12px; font-size: 18px; color: #1e3a5f;">Yêu cầu bổ sung hồ sơ đăng ký thẻ thư viện</h2>
                <p style="font-size: 14px; color: #475569; line-height: 1.5;">
                    Hồ sơ đăng ký thẻ của bạn tạm thời chưa đạt yêu cầu xét duyệt với lý do:
                </p>
                <div style="margin: 14px 0; padding: 12px 14px; background: #fffbeb; border: 1px solid #fde68a; border-radius: 8px; font-size: 13px; color: #92400e; line-height: 1.5;">
                    {safeReason}
                </div>
                <p style="font-size: 14px; color: #475569; line-height: 1.5;">
                    Bạn không cần đóng lại lệ phí. Vui lòng nhấn vào nút bên dưới để cập nhật lại thông tin hoặc hình ảnh:
                </p>
                <div style="margin: 22px 0; text-align: center;">
                    <a href="{safeUrl}" style="display: inline-block; padding: 12px 24px; background: #1e3a5f; color: #ffffff; text-decoration: none; border-radius: 8px; font-size: 14px; font-weight: 600;">
                        Bổ sung hồ sơ ngay
                    </a>
                </div>
                <p style="font-size: 12px; color: #64748b; line-height: 1.5;">
                    Liên kết có hiệu lực trong <strong>{expireDays} ngày</strong> và chỉ sử dụng được một lần.
                    Nếu nút không bấm được, hãy sao chép đường dẫn sau vào trình duyệt:<br />
                    <span style="word-break: break-all; color: #1e3a5f;">{safeUrl}</span>
                </p>
            </div>
            """
        };
        message.To.Add(toEmail);

        using var client = new SmtpClient(_options.Host, _options.Port)
        {
            Credentials = new NetworkCredential(_options.Username, _options.Password),
            EnableSsl = _options.EnableSsl
        };

        await client.SendMailAsync(message, cancellationToken);
    }


    public async Task SendNotificationBatchEmailAsync(
    IReadOnlyList<string> toEmails,
    string title,
    string message,
    string? targetUrl = null,
    CancellationToken cancellationToken = default)
    {
        if (toEmails.Count == 0) return;

        if (string.IsNullOrWhiteSpace(_options.Username) || string.IsNullOrWhiteSpace(_options.Password))
        {
            _logger.LogWarning(
                "[DEV NOTIFICATION EMAIL] Chưa cấu hình SMTP. Giả lập gửi '{Title}' tới {Count} địa chỉ email. Link: {Url}",
                title, toEmails.Count, targetUrl ?? "N/A");
            return;
        }

        var fromAddress = string.IsNullOrWhiteSpace(_options.FromEmail) ? _options.Username : _options.FromEmail;
        var safeTitle = WebUtility.HtmlEncode(title);
        var safeHtmlMessage = SafeMarkDownRerender.ToSafeHtml(message);

        var ctaHtml = !string.IsNullOrWhiteSpace(targetUrl)
            ? $"""
           <div style="margin-top: 20px; text-align: center;">
               <a href="{WebUtility.HtmlEncode(targetUrl)}"
                  style="display: inline-block; padding: 11px 22px; background: #1e3a5f; color: #ffffff; text-decoration: none; border-radius: 8px; font-size: 13px; font-weight: 600;">
                   Xem chi tiết trên Thư Viện Thành Phố
               </a>
           </div>
           """
            : string.Empty;

        var htmlBody = $"""
        <div style="font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, sans-serif; max-width: 560px; margin: 0 auto; padding: 24px; border: 1px solid #e2e8f0; border-radius: 12px; color: #0f172a;">
            <div style="font-size: 11px; font-weight: 700; text-transform: uppercase; letter-spacing: 1px; color: #b45309; margin-bottom: 8px;">
                Thông báo từ Thư Viện Thành Phố
            </div>
            <h2 style="margin: 0 0 14px; font-size: 18px; color: #1e3a5f; line-height: 1.4;">{safeTitle}</h2>
            <div style="font-size: 14px; color: #334155; line-height: 1.65; background: #f8fafc; padding: 16px; border-radius: 8px; border: 1px solid #e2e8f0;">
                {safeHtmlMessage}
            </div>
            {ctaHtml}
            <p style="margin-top: 18px; font-size: 12px; color: #64748b;">
                Email này được gửi tự động từ hệ thống quản lý Thư Viện Thành Phố. Vui lòng không trả lời trực tiếp email này.
            </p>
        </div>
        """;

        using var client = new SmtpClient(_options.Host, _options.Port)
        {
            Credentials = new NetworkCredential(_options.Username, _options.Password),
            EnableSsl = _options.EnableSsl,
            Timeout = 20000
        };

        foreach (var email in toEmails)
        {
            if (cancellationToken.IsCancellationRequested) break;

            try
            {
                using var mail = new MailMessage
                {
                    From = new MailAddress(fromAddress, _options.FromName),
                    Subject = $"[Thư viện] {title}",
                    IsBodyHtml = true,
                    Body = htmlBody
                };
                mail.To.Add(email);

                await client.SendMailAsync(mail, cancellationToken);

                if (toEmails.Count > 1)
                {
                    await Task.Delay(150, cancellationToken);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Gửi email thông báo '{Title}' tới {Email} thất bại.", title, email);
            }
        }
    }
}