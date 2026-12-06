using Microsoft.AspNetCore.Http;
using WebsiteQuanLyThuVien.DTOs.Requests;
using WebsiteQuanLyThuVien.DTOs.Responses;

namespace WebsiteQuanLyThuVien.Services.Payment;

public interface IPaymentService
{
    Task<CreateVnpayPaymentResponse> CreateVnpayChargePaymentAsync(
        Guid userId,
        CreateVnpayPaymentRequest request,
        string clientIp,
        string fallbackReturnUrl,
        CancellationToken cancellationToken = default);

    Task<CreateVnpayPaymentResponse> CreateVnpayCardRenewalPaymentAsync(
        Guid userId,
        string clientIp,
        string fallbackReturnUrl,
        CancellationToken cancellationToken = default);

    Task<PaymentStatusResponse> GetPaymentStatusAsync(
        Guid userId,
        string transactionCode,
        CancellationToken cancellationToken = default);

    Task<VnpayCallbackResult> ProcessVnpayCallbackAsync(
        IQueryCollection query,
        CancellationToken cancellationToken = default);
}