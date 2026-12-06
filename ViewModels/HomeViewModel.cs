
using WebsiteQuanLyThuVien.Models;

namespace WebsiteQuanLyThuVien.ViewModels;

public class HomeViewModel
{
    public List<CategoryViewModel> Categories { get; set; } = new();
    public List<HomeBookItemViewModel> MostBorrowedBooks { get; set; } = new();
    public List<HomeBookItemViewModel> NewestBooks { get; set; } = new();
}

public class HomeBookItemViewModel
{
    public Guid Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string CoverUrl { get; set; } = "/images/default-book.png";
    public string Authors { get; set; } = "Chưa xác định";
    public string? DocumentTypeName { get; set; }
    public int? PublicationYear { get; set; }
    public int BorrowCount { get; set; }
    public int AvailableCopies { get; set; }
    public int TotalCopies { get; set; }
}

