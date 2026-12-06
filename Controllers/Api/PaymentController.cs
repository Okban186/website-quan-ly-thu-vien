using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WebsiteQuanLyThuVien.DTOs.Requests;
using WebsiteQuanLyThuVien.Exceptions;
using WebsiteQuanLyThuVien.Services.Payment;

namespace WebsiteQuanLyThuVien.Controllers.Api;

[Route("api/payments")]
public class PaymentsController : Controller
{
    private readonly IPaymentService _paymentService;

    public PaymentsController(IPaymentService paymentService)
    {
        _paymentService = paymentService;
    }

    [HttpPost("vnpay/create")]
    [AuthorizeExceptRole("ADMIN")]
    public async Task<IActionResult> CreateVnpayChargePayment(
        [FromBody] CreateVnpayPaymentRequest request,
        CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        var result = await _paymentService.CreateVnpayChargePaymentAsync(
            userId,
            request,
            GetClientIp(),
            GetFallbackReturnUrl(),
            cancellationToken);

        return Ok(result);
    }

    [HttpPost("vnpay/card-renewal")]
    [AuthorizeExceptRole("ADMIN")]
    public async Task<IActionResult> CreateVnpayCardRenewal(CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        var result = await _paymentService.CreateVnpayCardRenewalPaymentAsync(
            userId,
            GetClientIp(),
            GetFallbackReturnUrl(),
            cancellationToken);

        return Ok(result);
    }

    [HttpGet("{transactionCode}/status")]
    [AuthorizeExceptRole("ADMIN")]
    public async Task<IActionResult> GetPaymentStatus(
        string transactionCode,
        CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        var result = await _paymentService.GetPaymentStatusAsync(userId, transactionCode, cancellationToken);
        return Ok(result);
    }

    [HttpGet("vnpay-ipn")]
    [AllowAnonymous]
    public async Task<IActionResult> VnpayIpn(CancellationToken cancellationToken)
    {
        var result = await _paymentService.ProcessVnpayCallbackAsync(Request.Query, cancellationToken);
        return Ok(new { RspCode = result.RspCode, Message = result.Message });
    }

    [HttpGet("vnpay-return")]
    [AllowAnonymous]
    public async Task<IActionResult> VnpayReturn(CancellationToken cancellationToken)
    {
        var result = await _paymentService.ProcessVnpayCallbackAsync(Request.Query, cancellationToken);

        var status = result.IsSuccess ? "success" : (result.IsCancelled ? "cancelled" : "failed");
        var txnCode = result.TransactionCode ?? string.Empty;

        string channelName;
        string fallbackUrl;
        string title;
        string subtitle;

        if (result.IsCardRegistration)
        {
            channelName = "card-reg-payment";
            fallbackUrl = "/CardRegistration/Register";
            title = result.IsSuccess
                ? "Thanh toán đăng ký thẻ thành công"
                : (result.IsCancelled ? "Đã hủy giao dịch đăng ký thẻ" : "Thanh toán đăng ký thẻ thất bại");
            subtitle = result.IsSuccess
                ? "Hồ sơ của bạn đã được chuyển sang trạng thái chờ thủ thư xét duyệt."
                : "Bạn có thể quay lại trang đăng ký thẻ để kiểm tra hoặc thực hiện lại.";
        }
        else if (result.IsCardRenewal)
        {
            channelName = "card-renewal-payment";
            fallbackUrl = $"/Account?tab=card&payment={status}&code={Uri.EscapeDataString(txnCode)}";
            title = result.IsSuccess
                ? "Gia hạn thẻ thư viện thành công"
                : (result.IsCancelled ? "Đã hủy giao dịch gia hạn thẻ" : "Thanh toán gia hạn thẻ thất bại");
            subtitle = result.IsSuccess
                ? "Thời hạn thẻ thư viện của bạn đã được tự động cộng thêm 12 tháng."
                : "Bạn có thể quay lại trang Tài khoản để thử lại.";
        }
        else
        {
            channelName = "charge-payment";
            fallbackUrl = $"/charges/mine?tab={(result.IsSuccess ? "PAID" : "UNPAID")}&payment={status}&code={Uri.EscapeDataString(txnCode)}";
            title = result.IsSuccess
                ? "Thanh toán phí phạt thành công"
                : (result.IsCancelled ? "Đã hủy giao dịch thanh toán" : "Thanh toán phí phạt thất bại");
            subtitle = result.IsSuccess
                ? "Các khoản phí liên quan đã được gạch nợ trên tài khoản của bạn."
                : "Bạn có thể quay lại trang Phí phạt để thử lại.";
        }

        var html = BuildVnpayReturnHtml(channelName, status, txnCode, title, subtitle, fallbackUrl);
        return Content(html, "text/html; charset=utf-8");
    }

    private Guid GetCurrentUserId()
    {
        var userIdValue = User.FindFirstValue(ClaimTypes.NameIdentifier)
                          ?? User.FindFirstValue("sub");

        if (!Guid.TryParse(userIdValue, out var userId))
        {
            throw new BusinessException("Không xác định được tài khoản người dùng.", StatusCodes.Status401Unauthorized);
        }

        return userId;
    }

    private string GetClientIp()
    {
        var forwarded = Request.Headers["X-Forwarded-For"].FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(forwarded))
        {
            return forwarded.Split(',')[0].Trim();
        }

        return HttpContext.Connection.RemoteIpAddress?.MapToIPv4().ToString() ?? "127.0.0.1";
    }

    private string GetFallbackReturnUrl()
    {
        return Url.Action(nameof(VnpayReturn), "Payments", null, Request.Scheme)
               ?? $"{Request.Scheme}://{Request.Host}/api/payments/vnpay-return";
    }

    private static string BuildVnpayReturnHtml(
        string channelName,
        string status,
        string transactionCode,
        string title,
        string subtitle,
        string fallbackUrl)
    {
        var color = status == "success" ? "#059669" : (status == "cancelled" ? "#d97706" : "#e11d48");
        var bg = status == "success" ? "#ecfdf5" : (status == "cancelled" ? "#fffbeb" : "#fff1f2");
        var icon = status == "success" ? "✓" : (status == "cancelled" ? "!" : "✕");

        var safeTitle = WebUtility.HtmlEncode(title);
        var safeSubtitle = WebUtility.HtmlEncode(subtitle);
        var safeTxn = WebUtility.HtmlEncode(transactionCode);
        var safeFallbackUrl = WebUtility.HtmlEncode(fallbackUrl);

        var jsChannel = JsonSerializer.Serialize(channelName);
        var jsPayload = JsonSerializer.Serialize(new { status, transactionCode });
        var jsFallbackUrl = JsonSerializer.Serialize(fallbackUrl);

        return $$"""
<!DOCTYPE html>
<html lang="vi">
<head>
    <meta charset="utf-8" />
    <meta name="viewport" content="width=device-width, initial-scale=1.0" />
    <title>{{safeTitle}}</title>
    <style>
        body { font-family: system-ui, -apple-system, sans-serif; background: #f8fafc; margin: 0; min-height: 100vh; display: flex; align-items: center; justify-content: center; padding: 16px; color: #0f172a; }
        .card { background: #fff; border: 1px solid #e2e8f0; border-radius: 16px; max-width: 420px; width: 100%; padding: 28px; text-align: center; box-shadow: 0 10px 25px rgba(15, 23, 42, 0.08); }
        .icon { width: 56px; height: 56px; border-radius: 9999px; background: {{bg}}; color: {{color}}; font-size: 28px; font-weight: 700; display: inline-flex; align-items: center; justify-content: center; margin-bottom: 14px; }
        h1 { font-size: 18px; margin: 0 0 8px; }
        p { font-size: 13px; color: #475569; margin: 0 0 14px; line-height: 1.5; }
        .code { font-family: ui-monospace, monospace; font-size: 12px; background: #f1f5f9; padding: 6px 10px; border-radius: 8px; display: inline-block; margin-bottom: 16px; color: #1e3a5f; font-weight: 600; }
        .btn { display: inline-block; background: #1e3a5f; color: #fff; text-decoration: none; font-size: 13px; font-weight: 600; padding: 10px 18px; border-radius: 10px; }
        .note { font-size: 11px; color: #94a3b8; margin-top: 12px; }
    </style>
</head>
<body>
    <div class="card">
        <div class="icon">{{icon}}</div>
        <h1>{{safeTitle}}</h1>
        <p>{{safeSubtitle}}</p>
        {{(string.IsNullOrWhiteSpace(safeTxn) ? "" : $"<div class=\"code\">Mã GD: {safeTxn}</div>")}}
        <div>
            <a class="btn" href="{{safeFallbackUrl}}">Quay lại hệ thống</a>
        </div>
        <p class="note">Tab này sẽ tự động đóng sau giây lát...</p>
    </div>
    <script>
        (function () {
            try {
                if (typeof BroadcastChannel !== 'undefined') {
                    const ch = new BroadcastChannel({{jsChannel}});
                    ch.postMessage({{jsPayload}});
                    ch.close();
                }
            } catch (e) {}

            setTimeout(function () {
                window.close();
                // Nếu trình duyệt chặn window.close() (không phải popup/tab mở bằng JS), tự chuyển về trang gốc
                setTimeout(function () {
                    window.location.href = {{jsFallbackUrl}};
                }, 400);
            }, 1500);
        })();
    </script>
</body>
</html>
""";
    }
}