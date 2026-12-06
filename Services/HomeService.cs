using Microsoft.EntityFrameworkCore;
using WebsiteQuanLyThuVien.Data;
using WebsiteQuanLyThuVien.DTOs;
using WebsiteQuanLyThuVien.Enums;
using WebsiteQuanLyThuVien.Repositories;
using WebsiteQuanLyThuVien.ViewModels;

namespace WebsiteQuanLyThuVien.Services;

public class HomeService : IHomeService
{
    private const int HomeBookLimit = 8; // 2 hàng x 4 cột trên desktop
    private const string DefaultBookCover = "/images/default-book.png";

    private readonly ICategoryRepository _categoryRepository;
    private readonly ApplicationDbContext _context;
    private readonly IFileStorageService _fileStorageService;

    public HomeService(
        ICategoryRepository categoryRepository,
        ApplicationDbContext context,
        IFileStorageService fileStorageService)
    {
        _categoryRepository = categoryRepository;
        _context = context;
        _fileStorageService = fileStorageService;
    }

    public async Task<HomeViewModel> GetHomeAsync(CancellationToken cancellationToken = default)
    {
        var categoryPage = await _categoryRepository.GetPagedAsync("", "", 1, 8);

        var activeRequestStatuses = new[]
        {
            BorrowRequestStatus.PENDING,
            BorrowRequestStatus.APPROVED,
            BorrowRequestStatus.READY_FOR_PICKUP,
            BorrowRequestStatus.DELIVERING
        };

        var finalizedItemStatuses = new[]
        {
            BorrowRequestItemStatus.CANCELLED,
            BorrowRequestItemStatus.REJECTED,
            BorrowRequestItemStatus.EXPIRED,
            BorrowRequestItemStatus.COMPLETED
        };

        // 1. Được mượn nhiều nhất
        var mostBorrowedRaw = await _context.Resources
            .AsNoTracking()
            .Where(r => r.Status == ResourceStatus.ACTIVE)
            .Select(r => new HomeBookProjection
            {
                Id = r.Id,
                Title = r.Title,
                PublicationYear = r.PublicationYear,
                DocumentTypeName = r.DocumentType != null ? r.DocumentType.Name : null,
                AuthorNames = r.ResourceAuthors.Select(ra => ra.Author.Name).ToList(),
                CoverObjectKey = r.ResourceImages
                    .OrderByDescending(img => img.IsPrimary)
                    .ThenBy(img => img.DisplayOrder)
                    .Select(img => img.File.ObjectKey)
                    .FirstOrDefault(),
                BorrowCount = r.LibraryItems
                    .SelectMany(li => li.LoanItems)
                    .Count(loi => loi.Loan.Status != LoanStatus.CANCELLED),
                TotalCopies = r.LibraryItems
                    .Count(li => li.Status != LibraryItemStatus.REMOVED),
                RawAvailableCopies = r.LibraryItems
                    .Count(li => li.Status == LibraryItemStatus.AVAILABLE),
                UnassignedPendingCount = r.BorrowRequestItems
                    .Count(bri => bri.LibraryItemId == null
                                  && activeRequestStatuses.Contains(bri.BorrowRequest.Status)
                                  && !finalizedItemStatuses.Contains(bri.Status)),
                SortDate = r.CreatedAt
            })
            .OrderByDescending(x => x.BorrowCount)
            .ThenByDescending(x => x.SortDate)
            .Take(HomeBookLimit)
            .ToListAsync(cancellationToken);

        // 2. Mới nhập (ưu tiên thời điểm nhập bản sao mới nhất, fallback về CreatedAt của đầu sách)
        var newestRaw = await _context.Resources
            .AsNoTracking()
            .Where(r => r.Status == ResourceStatus.ACTIVE)
            .Select(r => new HomeBookProjection
            {
                Id = r.Id,
                Title = r.Title,
                PublicationYear = r.PublicationYear,
                DocumentTypeName = r.DocumentType != null ? r.DocumentType.Name : null,
                AuthorNames = r.ResourceAuthors.Select(ra => ra.Author.Name).ToList(),
                CoverObjectKey = r.ResourceImages
                    .OrderByDescending(img => img.IsPrimary)
                    .ThenBy(img => img.DisplayOrder)
                    .Select(img => img.File.ObjectKey)
                    .FirstOrDefault(),
                BorrowCount = r.LibraryItems
                    .SelectMany(li => li.LoanItems)
                    .Count(loi => loi.Loan.Status != LoanStatus.CANCELLED),
                TotalCopies = r.LibraryItems
                    .Count(li => li.Status != LibraryItemStatus.REMOVED),
                RawAvailableCopies = r.LibraryItems
                    .Count(li => li.Status == LibraryItemStatus.AVAILABLE),
                UnassignedPendingCount = r.BorrowRequestItems
                    .Count(bri => bri.LibraryItemId == null
                                  && activeRequestStatuses.Contains(bri.BorrowRequest.Status)
                                  && !finalizedItemStatuses.Contains(bri.Status)),
                SortDate = r.LibraryItems
                    .Where(li => li.Status != LibraryItemStatus.REMOVED)
                    .Select(li => (DateTime?)(li.AcquiredAt ?? li.CreatedAt))
                    .Max() ?? r.CreatedAt
            })
            .OrderByDescending(x => x.SortDate)
            .Take(HomeBookLimit)
            .ToListAsync(cancellationToken);

        // Gộp & lọc trùng ObjectKey để tạo URL ảnh 1 lần duy nhất
        var distinctKeys = mostBorrowedRaw
            .Concat(newestRaw)
            .Select(x => x.CoverObjectKey)
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .Distinct()
            .ToList();

        var urlPairs = await Task.WhenAll(distinctKeys.Select(async key =>
            (Key: key!, Url: await _fileStorageService.CreatePublicGetUrlAsync(key!))));

        var coverUrlMap = urlPairs.ToDictionary(x => x.Key, x => x.Url);

        return new HomeViewModel
        {
            Categories = categoryPage.Items.Select(x => new CategoryViewModel
            {
                Id = x.Id,
                Name = x.Name,
                ResourceCount = x.ResourceCount
            }).ToList(),
            MostBorrowedBooks = mostBorrowedRaw.Select(x => MapToBookItem(x, coverUrlMap)).ToList(),
            NewestBooks = newestRaw.Select(x => MapToBookItem(x, coverUrlMap)).ToList()
        };
    }

    private static HomeBookItemViewModel MapToBookItem(
        HomeBookProjection item,
        Dictionary<string, string> coverUrlMap)
    {
        var coverUrl = !string.IsNullOrWhiteSpace(item.CoverObjectKey)
                       && coverUrlMap.TryGetValue(item.CoverObjectKey, out var url)
            ? url
            : DefaultBookCover;

        return new HomeBookItemViewModel
        {
            Id = item.Id,
            Title = item.Title,
            CoverUrl = coverUrl,
            Authors = item.AuthorNames.Count > 0
                ? string.Join(", ", item.AuthorNames)
                : "Chưa xác định",
            DocumentTypeName = item.DocumentTypeName,
            PublicationYear = item.PublicationYear,
            BorrowCount = item.BorrowCount,
            AvailableCopies = Math.Max(0, item.RawAvailableCopies - item.UnassignedPendingCount),
            TotalCopies = item.TotalCopies
        };
    }

    private sealed class HomeBookProjection
    {
        public Guid Id { get; set; }
        public string Title { get; set; } = string.Empty;
        public int? PublicationYear { get; set; }
        public string? DocumentTypeName { get; set; }
        public List<string> AuthorNames { get; set; } = new();
        public string? CoverObjectKey { get; set; }
        public int BorrowCount { get; set; }
        public int TotalCopies { get; set; }
        public int RawAvailableCopies { get; set; }
        public int UnassignedPendingCount { get; set; }
        public DateTime SortDate { get; set; }
    }
}