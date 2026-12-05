using System.ComponentModel.DataAnnotations;

namespace WebsiteQuanLyThuVien.DTOs.Requests;

public static class NotificationTypes
{
    public const string Broadcast = "BROADCAST";
    public const string System = "SYSTEM";
    public const string Borrow = "BORROW";
    public const string Card = "CARD";
    public const string Payment = "PAYMENT";

    public const string LoanReminder = "LOAN_REMINDER";
    public const string CardReminder = "CARD_REMINDER";
}

public class CreateBroadcastNotificationRequest
{
    [Required(ErrorMessage = "Vui lòng nhập tiêu đề thông báo.")]
    [StringLength(255, ErrorMessage = "Tiêu đề tối đa 255 ký tự.")]
    public string Title { get; set; } = string.Empty;

    [Required(ErrorMessage = "Vui lòng nhập nội dung thông báo.")]
    [StringLength(1000, ErrorMessage = "Nội dung tối đa 1000 ký tự.")]
    public string Message { get; set; } = string.Empty;

    [StringLength(500, ErrorMessage = "Đường dẫn liên kết tối đa 500 ký tự.")]
    public string? ActionUrl { get; set; }

    public bool SendEmail { get; set; } = true;
}