namespace WebsiteQuanLyThuVien.Services.Notifications;

public static class NotificationLinks
{
    public static class BorrowTabs
    {
        public const string Borrowed = "borrowed";
        public const string History = "history";
    }

    public static class ChargeTabs
    {
        public const string Unpaid = "UNPAID";
        public const string Paid = "PAID";
    }

    public static class AccountTabs
    {
        public const string Info = "info";
        public const string Card = "card";
        public const string Security = "security";
    }

    public static string NotificationDetail(Guid notificationId)
        => $"/notifications/detail/{notificationId}";

    public static string BorrowManagement(string? tab = null)
        => string.IsNullOrWhiteSpace(tab)
            ? "/borrows/management"
            : $"/borrows/management?tab={Uri.EscapeDataString(tab)}";

    public static string MyCharges(string? tab = null)
        => string.IsNullOrWhiteSpace(tab)
            ? "/charges/mine"
            : $"/charges/mine?tab={Uri.EscapeDataString(tab)}";

    public static string Account(string? tab = null)
        => string.IsNullOrWhiteSpace(tab)
            ? "/Account"
            : $"/Account?tab={Uri.EscapeDataString(tab)}";

    public static string ResourceDetail(Guid resourceId)
        => $"/Resource/Detail/{resourceId}";
}