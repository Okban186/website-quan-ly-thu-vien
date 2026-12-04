using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using WebsiteQuanLyThuVien.Enums;

namespace WebsiteQuanLyThuVien.DTOs.Requests;

public class SendCardRegistrationOtpRequest
{
    [Required(ErrorMessage = "Vui lòng nhập địa chỉ email.")]
    [EmailAddress(ErrorMessage = "Địa chỉ email không hợp lệ.")]
    public string Email { get; set; } = string.Empty;
}

public class VerifyCardRegistrationOtpRequest
{
    [Required, EmailAddress]
    public string Email { get; set; } = string.Empty;

    [Required(ErrorMessage = "Vui lòng nhập mã xác thực 6 chữ số.")]
    [StringLength(6, MinimumLength = 6, ErrorMessage = "Mã xác thực gồm đúng 6 chữ số.")]
    public string OtpCode { get; set; } = string.Empty;
}

public class CreateCardRegistrationUploadSessionRequest
{
    public string? EmailVerificationToken { get; set; }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public UploadType UploadType { get; set; }
}

public class SubmitCardRegistrationRequest
{
    [Required]
    public string EmailVerificationToken { get; set; } = string.Empty;

    [Required(ErrorMessage = "Vui lòng nhập họ và tên.")]
    [MaxLength(255)]
    public string FullName { get; set; } = string.Empty;

    [Required, EmailAddress, MaxLength(255)]
    public string Email { get; set; } = string.Empty;

    [Required(ErrorMessage = "Vui lòng nhập số điện thoại.")]
    [MaxLength(30)]
    public string Phone { get; set; } = string.Empty;

    [Required(ErrorMessage = "Vui lòng nhập số CCCD.")]
    [MaxLength(100)]
    public string IdDocumentNumber { get; set; } = string.Empty;

    public Guid? AvatarUploadSessionId { get; set; }
    public Guid? IdFrontUploadSessionId { get; set; }
    public Guid? IdBackUploadSessionId { get; set; }
}

public class ResubmitCardRegistrationRequest
{
    [Required]
    public string EmailVerificationToken { get; set; } = string.Empty;

    [Required(ErrorMessage = "Vui lòng nhập họ và tên.")]
    [MaxLength(255)]
    public string FullName { get; set; } = string.Empty;

    [Required(ErrorMessage = "Vui lòng nhập số điện thoại.")]
    [MaxLength(30)]
    public string Phone { get; set; } = string.Empty;

    [Required(ErrorMessage = "Vui lòng nhập số CCCD.")]
    [MaxLength(100)]
    public string IdDocumentNumber { get; set; } = string.Empty;

    public Guid? AvatarUploadSessionId { get; set; }
    public Guid? IdFrontUploadSessionId { get; set; }
    public Guid? IdBackUploadSessionId { get; set; }
}