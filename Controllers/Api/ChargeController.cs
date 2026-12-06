using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using WebsiteQuanLyThuVien.Enums;
using WebsiteQuanLyThuVien.Exceptions;
using WebsiteQuanLyThuVien.Services;

namespace WebsiteQuanLyThuVien.Controllers.Api;

[Route("api/charges")]
[AuthorizeExceptRole("ADMIN")]
public class ChargesController : Controller
{
    private readonly IChargeService _chargeService;

    public ChargesController(IChargeService chargeService)
    {
        _chargeService = chargeService;
    }

    [HttpGet("mine")]
    public async Task<IActionResult> GetMyCharges([FromQuery] ChargeStatus status = ChargeStatus.UNPAID,[FromQuery] int page = 1,[FromQuery] int pageSize = 10,CancellationToken cancellationToken = default)
    {
        if (status != ChargeStatus.UNPAID && status != ChargeStatus.PAID)
        {
            throw new BusinessException("Trạng thái khoản phí không hợp lệ.", StatusCodes.Status400BadRequest);
        }

        var userIdValue = User.FindFirstValue(ClaimTypes.NameIdentifier)
                          ?? User.FindFirstValue("sub");

        if (!Guid.TryParse(userIdValue, out var userId))
        {
            throw new BusinessException("Không xác định được tài khoản người dùng.", StatusCodes.Status401Unauthorized);
        }

        var result = await _chargeService.GetMemberChargesAsync(
            userId,
            status,
            page,
            pageSize,
            cancellationToken);

        return Ok(result);
    }
}