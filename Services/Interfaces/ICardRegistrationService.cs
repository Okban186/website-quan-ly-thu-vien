using WebsiteQuanLyThuVien.DTOs.Requests;
using WebsiteQuanLyThuVien.DTOs.Responses;

namespace WebsiteQuanLyThuVien.Services;

public interface ICardRegistrationService
{
    Task<SendOtpResponse> SendOtpAsync(SendCardRegistrationOtpRequest request, CancellationToken cancellationToken = default);
    Task<VerifyOtpResponse> VerifyOtpAsync(VerifyCardRegistrationOtpRequest request, CancellationToken cancellationToken = default);
    Task<CreateUploadSessionResponse> CreateUploadSessionAsync(CreateCardRegistrationUploadSessionRequest request, CancellationToken cancellationToken = default);
    Task<SubmitCardRegistrationResponse> SubmitAndCreatePaymentAsync(SubmitCardRegistrationRequest request, string clientIp, string fallbackReturnUrl, CancellationToken cancellationToken = default);
    Task ResubmitAsync(ResubmitCardRegistrationRequest request, CancellationToken cancellationToken = default);

    Task<CardRegistrationPaymentStatusResponse> GetPaymentStatusAsync(string transactionCode, string emailVerificationToken, CancellationToken cancellationToken = default);
}