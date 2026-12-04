using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using WebsiteQuanLyThuVien.DTOs.Requests;
using WebsiteQuanLyThuVien.Services;

namespace WebsiteQuanLyThuVien.Controllers.Api;

[ApiController]
[AllowAnonymous]
[Route("api/card-registrations")]
public class CardRegistrationController : ControllerBase
{
    private readonly ICardRegistrationService _service;

    public CardRegistrationController(ICardRegistrationService service)
    {
        _service = service;
    }

    [HttpPost("send-otp")]
    [EnableRateLimiting("card-reg-otp")]
    public async Task<IActionResult> SendOtp(
        [FromBody] SendCardRegistrationOtpRequest request,
        CancellationToken cancellationToken)
        => Ok(await _service.SendOtpAsync(request, cancellationToken));

    [HttpPost("verify-otp")]
    [EnableRateLimiting("card-reg-otp")]
    public async Task<IActionResult> VerifyOtp(
        [FromBody] VerifyCardRegistrationOtpRequest request,
        CancellationToken cancellationToken)
        => Ok(await _service.VerifyOtpAsync(request, cancellationToken));

    [HttpPost("upload-sessions")]
    public async Task<IActionResult> CreateUploadSession(
        [FromBody] CreateCardRegistrationUploadSessionRequest request,
        CancellationToken cancellationToken)
        => Ok(await _service.CreateUploadSessionAsync(request, cancellationToken));


    [HttpPost("submit")]
    [EnableRateLimiting("card-reg-submit")]
    public async Task<IActionResult> Submit(
        [FromBody] SubmitCardRegistrationRequest request,
        CancellationToken cancellationToken)
    {
        var clientIp = HttpContext.Request.Headers["X-Forwarded-For"].FirstOrDefault()
                       ?? HttpContext.Connection.RemoteIpAddress?.ToString()
                       ?? "127.0.0.1";
        var fallbackReturnUrl = $"{Request.Scheme}://{Request.Host}/api/payments/vnpay-return";

        return Ok(await _service.SubmitAndCreatePaymentAsync(request, clientIp, fallbackReturnUrl, cancellationToken));
    }


    [HttpPost("resubmit")]
    [EnableRateLimiting("card-reg-submit")]
    public async Task<IActionResult> Resubmit(
        [FromBody] ResubmitCardRegistrationRequest request,
        CancellationToken cancellationToken)
    {
        await _service.ResubmitAsync(request, cancellationToken);
        return Ok(new { message = "Hồ sơ của bạn đã được cập nhật và gửi lại thủ thư xét duyệt." });
    }

    [HttpGet("payment-status/{transactionCode}")]
    public async Task<IActionResult> GetPaymentStatus(
    string transactionCode,
    [FromQuery] string token,
    CancellationToken cancellationToken)
    {
        var result = await _service.GetPaymentStatusAsync(transactionCode, token, cancellationToken);
        return Ok(result);
    }
}