using Microsoft.EntityFrameworkCore;
using WebsiteQuanLyThuVien.Data;
using WebsiteQuanLyThuVien.DTOs;
using WebsiteQuanLyThuVien.DTOs.Requests;
using WebsiteQuanLyThuVien.DTOs.Response;
using WebsiteQuanLyThuVien.DTOs.Responses;
using WebsiteQuanLyThuVien.DTOs.ViewModels;
using WebsiteQuanLyThuVien.Enums;
using WebsiteQuanLyThuVien.Exceptions;
using WebsiteQuanLyThuVien.Models;
using WebsiteQuanLyThuVien.Repositories;
using WebsiteQuanLyThuVien.Services.Storage;

namespace WebsiteQuanLyThuVien.Services;

public class ResourceService : IResourceService
{
    private readonly IResourceRepository _resourceRepository;
    private readonly ApplicationDbContext _context;

    private readonly IFileStorageService _fileStorageService;

    public ResourceService(IResourceRepository resourceRepository, ApplicationDbContext context, IFileStorageService fileStorageService)
    {
        _resourceRepository = resourceRepository;
        _context = context;
        _fileStorageService = fileStorageService;
    }

    public async Task<PagedResult<ResourceSearchItemDto>> AdvancedSearchAsync(ReaderResourceSearchRequest request, CancellationToken cancellationToken)
    {
        request.Keyword = request.Keyword?.Trim();

        if (request.Page < 1)
        {
            request.Page = 1;
        }

        request.PageSize = 12;


        var result = await _resourceRepository.AdvancedSearchAsync(request, cancellationToken);

        return result;
    }
    public async Task<ResourceDetailViewModel?> GetResourceDetailAsync(Guid? userId, string id, CancellationToken cancellationToken = default)
    {
        if (!Guid.TryParse(id, out Guid fid))
            return null;

        var resource = await _context.Resources
            .AsNoTracking()
            .Include(c => c.ResourceCategories)
                .ThenInclude(rc => rc.Category)
            .Include(au => au.ResourceAuthors)
                .ThenInclude(ra => ra.Author)
            .Include(dc => dc.DocumentType)
            .Include(pl => pl.Publisher)
            .FirstOrDefaultAsync(r => r.Id == fid, cancellationToken);

        if (resource == null)
            return null;

        var resourceImages = await _context.ResourceImages
            .AsNoTracking()
            .Include(r => r.File)
            .Where(ri => ri.ResourceId == fid)
            .OrderByDescending(ri => ri.IsPrimary)
            .ThenBy(ri => ri.DisplayOrder)
            .ToListAsync(cancellationToken);

        var images = (await Task.WhenAll(resourceImages.Select(async ri =>
            new ResourceDetailViewModel.ImageResourceItem(
                await _fileStorageService.CreatePublicGetUrlAsync(ri.File.ObjectKey),
                ri.DisplayOrder,
                ri.IsPrimary
            )
        ))).ToList();

        var categoryNames = resource.ResourceCategories
            .Select(rc => rc.Category.Name)
            .ToList();

        var authorNames = resource.ResourceAuthors
            .Select(ra => ra.Author.Name)
            .ToList();

        int totalCopies = await _context.LibraryItems
            .AsNoTracking()
            .CountAsync(lb => lb.ResourceId == fid, cancellationToken);

        int rawAvailableCopies = await _context.LibraryItems
            .AsNoTracking()
            .CountAsync(lb => lb.ResourceId == fid && lb.Status == LibraryItemStatus.AVAILABLE, cancellationToken);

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

        var activeLoanStatuses = new[]
        {
        LoanItemStatus.BORROWED,
        LoanItemStatus.OVERDUE
    };

        // Trừ đi các yêu cầu đang chờ chưa gán bản sao để khớp số lượng khả dụng thực tế khi đặt
        int unassignedPendingCount = await _context.BorrowRequestItems
            .AsNoTracking()
            .CountAsync(bri => bri.ResourceId == fid
                               && bri.LibraryItemId == null
                               && activeRequestStatuses.Contains(bri.BorrowRequest.Status)
                               && !finalizedItemStatuses.Contains(bri.Status),
                      cancellationToken);

        int availableCopies = Math.Max(0, rawAvailableCopies - unassignedPendingCount);

        var phone = "";
        var address = "";
        bool isInCart = false;
        bool isBorrowing = false;

        if (userId.HasValue)
        {
            var userProfile = await _context.Users
                .AsNoTracking()
                .Where(u => u.Id == userId.Value)
                .Select(u => new
                {
                    u.Phone,
                    u.Address,
                    MemberId = u.LibraryMember != null ? (Guid?)u.LibraryMember.Id : null
                })
                .FirstOrDefaultAsync(cancellationToken);

            phone = userProfile?.Phone ?? "";
            address = userProfile?.Address ?? "";

            if (userProfile?.MemberId.HasValue == true)
            {
                Guid memberId = userProfile.MemberId.Value;

                isInCart = await _context.BorrowCartItems
                    .AsNoTracking()
                    .AnyAsync(bc => bc.MemberId == memberId && bc.ResourceId == fid, cancellationToken);

                bool hasActiveRequest = await _context.BorrowRequestItems
                    .AsNoTracking()
                    .AnyAsync(bri => bri.BorrowRequest.MemberId == memberId
                                   && bri.ResourceId == fid
                                   && activeRequestStatuses.Contains(bri.BorrowRequest.Status)
                                   && !finalizedItemStatuses.Contains(bri.Status),
                              cancellationToken);

                bool hasActiveLoan = await _context.LoanItems
                    .AsNoTracking()
                    .AnyAsync(li => li.Loan.MemberId == memberId
                                   && li.LibraryItem.ResourceId == fid
                                   && activeLoanStatuses.Contains(li.Status),
                              cancellationToken);

                isBorrowing = hasActiveRequest || hasActiveLoan;
            }
        }

        return new ResourceDetailViewModel
        {
            Id = resource.Id,
            Title = resource.Title,
            Images = images,
            Phone = phone,
            Address = address,
            PhysicalDescription = resource.PhysicalDescription!,
            ISBN = resource.Isbn!,
            Categories = categoryNames,
            Authors = authorNames,
            IsInCart = isInCart,
            DocumentTypeName = resource.DocumentType.Name,
            Description = resource.Description,
            PublisherName = resource.Publisher.Name,
            PublicationYear = resource.PublicationYear,
            AvailableCopies = availableCopies,
            TotalCopies = totalCopies,
            IsBorrowing = isBorrowing
        };
    }

    public async Task<ResourceCopiesResponse?> GetResourceCopiesAsync(Guid resourceId, int page = 1, int pageSize = 5, CancellationToken cancellationToken = default)
    {

        if (page < 1)
            page = 1;

        var query = _context.LibraryItems
            .AsNoTracking()
            .Where(x =>
                x.ResourceId == resourceId &&
                x.Status != LibraryItemStatus.REMOVED);

        int totalItems = await query.CountAsync(cancellationToken);

        // Thống kê 3 nhóm trạng thái
        var statistics = await query
            .GroupBy(x => 1)
            .Select(g => new
            {
                Available = g.Count(x =>
                    x.Status == LibraryItemStatus.AVAILABLE),

                Borrowing = g.Count(x =>
                    x.Status == LibraryItemStatus.RESERVED ||
                    x.Status == LibraryItemStatus.BORROWED),

                Processing = g.Count(x =>
                    x.Status == LibraryItemStatus.RETURNED_PENDING_CHECK ||
                    x.Status == LibraryItemStatus.LOST ||
                    x.Status == LibraryItemStatus.DAMAGED ||
                    x.Status == LibraryItemStatus.MAINTENANCE)
            })
            .FirstOrDefaultAsync(cancellationToken);

        var copies = await query
            .OrderBy(x => x.Barcode)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(x => new ResourceCopiesResponse.ResourceCopyItem
            {
                Barcode = x.Barcode,
                Status = x.Status,
                LocationName = x.Location != null
                    ? x.Location.Name
                    : null
            })
            .ToListAsync(cancellationToken);

        return new ResourceCopiesResponse
        {
            AvailableCopies = statistics?.Available ?? 0,
            BorrowingCopies = statistics?.Borrowing ?? 0,
            ProcessingCopies = statistics?.Processing ?? 0,

            Copies = new PagedResult<ResourceCopiesResponse.ResourceCopyItem>
            {
                Items = copies,
                Page = page,
                PageSize = pageSize,
                TotalItems = totalItems
            }
        };
    }


    public async Task<ResourceSuggestionResponse> GetSuggestionsAsync(Guid resourceId, CancellationToken cancellationToken = default)
    {
        var exists = await _context.Resources.AnyAsync(x => x.Id == resourceId, cancellationToken);

        if (!exists)
            throw new BusinessException("Id này không tồn tại");

        var categoryIds = await _context.ResourceCategories
            .Where(rc => rc.ResourceId == resourceId)
            .Select(rc => rc.CategoryId)
            .ToListAsync(cancellationToken);

        if (categoryIds.Count == 0)
            return new ResourceSuggestionResponse();

        var rawSuggestions = await _context.Resources
            .AsNoTracking()
            .Where(r =>
                r.Id != resourceId &&
                r.ResourceCategories.Any(rc =>
                    categoryIds.Contains(rc.CategoryId)))
            .Select(r => new
            {
                r.Id,
                r.Title,
                PublishYear = r.PublicationYear ?? 0,
                MatchingCategoryCount = r.ResourceCategories
                    .Count(rc => categoryIds.Contains(rc.CategoryId)),

                Categories = r.ResourceCategories
                    .Select(rc => rc.Category.Name)
                    .ToList(),

                Authors = r.ResourceAuthors
                    .Select(ra => ra.Author.Name)
                    .ToList(),

                ObjectKey = r.ResourceImages
                    .OrderByDescending(img => img.IsPrimary)
                    .ThenBy(img => img.DisplayOrder)
                    .Select(img => img.File != null ? img.File.ObjectKey : null)
                    .FirstOrDefault()
            })
            .OrderByDescending(x => x.MatchingCategoryCount)
            .ThenBy(x => x.Title)
            .Take(5)
            .ToListAsync(cancellationToken);

        if (rawSuggestions.Count == 0)
            return new ResourceSuggestionResponse();


        var suggestionIds = rawSuggestions.Select(x => x.Id).ToList();

        var availableCopiesDict = await _context.LibraryItems
            .AsNoTracking()
            .Where(li => suggestionIds.Contains(li.ResourceId) && li.Status == LibraryItemStatus.AVAILABLE)
            .GroupBy(li => li.ResourceId)
            .Select(g => new { ResourceId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.ResourceId, x => x.Count, cancellationToken);

        var suggestions = await Task.WhenAll(rawSuggestions.Select(async x => new ResourceSuggestionResponse.ResourceSuggestionItem
        {
            Id = x.Id,
            Title = x.Title,
            Categories = x.Categories,
            Authors = x.Authors,
            PublishYear = x.PublishYear,
            AvailableCopies = availableCopiesDict.TryGetValue(x.Id, out var count) ? count : 0,

            CoverUrl = !string.IsNullOrEmpty(x.ObjectKey)
                ? await _fileStorageService.CreatePublicGetUrlAsync(x.ObjectKey)
                : null
        }));

        return new ResourceSuggestionResponse { Items = suggestions.ToList() };
    }


}