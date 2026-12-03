using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WebsiteQuanLyThuVien.DTOs.Requests;
using WebsiteQuanLyThuVien.Exceptions;
using WebsiteQuanLyThuVien.Services.Payment;

namespace WebsiteQuanLyThuVien.Controllers.Api;

[ApiController]
[Route("api/payment")]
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

        var fallbackReturnUrl = $"{Request.Scheme}://{Request.Host}/api/payment/vnpay-return";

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

        var status = result.IsSuccess ? "success" : result.IsCancelled ? "cancelled" : "failed";
        var code = Uri.EscapeDataString(result.TransactionCode ?? string.Empty);

        return Redirect($"/charges/mine?payment={status}&code={code}");
    }
}