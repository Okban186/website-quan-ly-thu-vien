using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WebsiteQuanLyThuVien.DTOs.Requests;
using WebsiteQuanLyThuVien.Exceptions;
using WebsiteQuanLyThuVien.Services.Payment;

namespace WebsiteQuanLyThuVien.Controllers.Api;

[ApiController]
[Route("api/payments")]
public class PaymentController : Controller
{
    private readonly IPaymentService _paymentService;

    public PaymentController(IPaymentService paymentService)
    {
        _paymentService = paymentService;
    }

    [HttpPost("vnpay/create")]
    [AuthorizeExceptRole("ADMIN")]
    public async Task<IActionResult> CreateVnpayPayment(
        [FromBody] CreateVnpayPaymentRequest request,
        CancellationToken cancellationToken)
    {
        var userIdValue = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(userIdValue, out var userId))
        {
            throw new BusinessException("Vui lòng đăng nhập lại.", StatusCodes.Status401Unauthorized);
        }

        var clientIp = HttpContext.Request.Headers["X-Forwarded-For"].FirstOrDefault()
                       ?? HttpContext.Connection.RemoteIpAddress?.ToString()
                       ?? "127.0.0.1";

        var fallbackReturnUrl = $"{Request.Scheme}://{Request.Host}/api/payments/vnpay-return";

        var result = await _paymentService.CreateVnpayChargePaymentAsync(
            userId, request, clientIp, fallbackReturnUrl, cancellationToken);

        return Ok(result);
    }

    /// <summary>Endpoint Server-to-Server mà VNPAY gọi tự động để xác nhận và gạch nợ.</summary>
    [AllowAnonymous]
    [HttpGet("vnpay-ipn")]
    public async Task<IActionResult> VnpayIpn(CancellationToken cancellationToken)
    {
        var result = await _paymentService.ProcessVnpayCallbackAsync(Request.Query, cancellationToken);

        // VNPAY bắt buộc JSON dùng đúng tên khóa PascalCase: RspCode, Message
        var json = JsonSerializer.Serialize(new { result.RspCode, result.Message });
        return Content(json, "application/json; charset=utf-8");
    }

    /// <summary>Endpoint trình duyệt người dùng quay về sau khi thanh toán trên cổng VNPAY.</summary>
    [AllowAnonymous]
    [HttpGet("vnpay-return")]
    public async Task<IActionResult> VnpayReturn(CancellationToken cancellationToken)
    {
        var result = await _paymentService.ProcessVnpayCallbackAsync(Request.Query, cancellationToken);

        var status = result.IsSuccess ? "PAID" : result.IsCancelled ? "CANCELLED" : "FAILED";
        var code = result.TransactionCode ?? string.Empty;

        if (!result.IsCardRegistration)
        {
            var queryStatus = result.IsSuccess ? "success" : result.IsCancelled ? "cancelled" : "failed";
            return Redirect($"/charges/mine?payment={queryStatus}&code={Uri.EscapeDataString(code)}");
        }

        var title = result.IsSuccess
            ? "Thanh toán thành công!"
            : result.IsCancelled
                ? "Bạn đã hủy giao dịch thanh toán"
                : "Thanh toán không thành công";

        var safeCode = System.Net.WebUtility.HtmlEncode(code);
        var html = $$"""
        <!DOCTYPE html>
        <html lang="vi">
        <head><meta charset="utf-8" /><title>{{title}}</title></head>
        <body style="font-family:system-ui,sans-serif;display:flex;align-items:center;justify-content:center;min-height:100vh;margin:0;background:#f8fafc;color:#0f172a;">
            <div style="background:#fff;padding:28px 32px;border-radius:12px;border:1px solid #e2e8f0;text-align:center;max-width:420px;">
                <h2 style="margin:0 0 8px;">{{title}}</h2>
                <p style="color:#475569;font-size:14px;">Mã giao dịch: <strong>{{safeCode}}</strong></p>
                <p style="color:#64748b;font-size:13px;">Trang đăng ký gốc đã tự động cập nhật. Bạn có thể đóng tab này.</p>
                <button onclick="window.close()" style="margin-top:12px;padding:10px 20px;border:0;border-radius:8px;background:#1e3a5f;color:#fff;cursor:pointer;font-weight:600;">
                    Đóng tab này
                </button>
            </div>
            <script>
                try {
                    const ch = new BroadcastChannel('card-reg-payment');
                    ch.postMessage({ transactionCode: "{{safeCode}}", status: "{{status}}" });
                    ch.close();
                } catch (_) {}
                setTimeout(() => { window.close(); }, 1500);
            </script>
        </body>
        </html>
        """;

        return Content(html, "text/html; charset=utf-8");
    }
}