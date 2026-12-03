namespace WebsiteQuanLyThuVien.DTOs.Requests;

public class CreateVnpayPaymentRequest
{
    /// <summary>Danh sách mã khoản phí cần thanh toán. Bỏ trống khi PayAllUnpaid = true.</summary>
    public List<Guid> ChargeIds { get; set; } = new();

    /// <summary>Thanh toán toàn bộ khoản phí UNPAID hiện có của độc giả.</summary>
    public bool PayAllUnpaid { get; set; }
}