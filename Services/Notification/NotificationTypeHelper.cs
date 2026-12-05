namespace WebsiteQuanLyThuVien.Services.Notifications;

public static class NotificationTypeHelper
{
    public static string GetLabel(string? type) => Normalize(type) switch
    {
        "BROADCAST" => "Thông báo thư viện",
        "SYSTEM" => "Hệ thống",
        "BORROW" => "Mượn / Trả",
        "LOAN_REMINDER" => "Nhắc hạn trả sách",
        "LOAN_RENEWAL" => "Gia hạn mượn",
        "CARD" => "Thẻ thư viện",
        "CARD_REMINDER" => "Nhắc hạn thẻ",
        "PAYMENT" => "Thanh toán / Phạt",
        _ => "Thông báo"
    };

    public static string GetBadgeClass(string? type) => Normalize(type) switch
    {
        "BROADCAST" => "bg-amber-100 text-amber-800",
        "SYSTEM" => "bg-slate-100 text-slate-700",
        "BORROW" => "bg-blue-100 text-blue-800",
        "LOAN_REMINDER" => "bg-orange-100 text-orange-800",
        "LOAN_RENEWAL" => "bg-sky-100 text-sky-800",
        "CARD" => "bg-emerald-100 text-emerald-800",
        "CARD_REMINDER" => "bg-teal-100 text-teal-800",
        "PAYMENT" => "bg-rose-100 text-rose-800",
        _ => "bg-slate-100 text-slate-700"
    };

    private static string Normalize(string? type)
        => (type ?? string.Empty).Trim().ToUpperInvariant();
}