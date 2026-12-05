using Microsoft.EntityFrameworkCore;
using WebsiteQuanLyThuVien.Data;
using WebsiteQuanLyThuVien.Enums;
using WebsiteQuanLyThuVien.Services.Email;

namespace WebsiteQuanLyThuVien.Services.Notifications;

public class NotificationEmailWorker : BackgroundService
{
    private const int BatchSize = 50;

    private readonly INotificationEmailQueue _queue;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IConfiguration _configuration;
    private readonly ILogger<NotificationEmailWorker> _logger;

    public NotificationEmailWorker(
        INotificationEmailQueue queue,
        IServiceScopeFactory scopeFactory,
        IConfiguration configuration,
        ILogger<NotificationEmailWorker> logger)
    {
        _queue = queue;
        _scopeFactory = scopeFactory;
        _configuration = configuration;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var job in _queue.ReadAllAsync(stoppingToken))
        {
            try
            {
                await ProcessJobAsync(job, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Lỗi gửi email nền cho thông báo {NotificationId}", job.NotificationId);
            }
        }
    }

    private async Task ProcessJobAsync(NotificationEmailJob job, CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var emailService = scope.ServiceProvider.GetRequiredService<IEmailService>();

        // [2] Tạo sẵn targetUrl 1 lần duy nhất trước vòng lặp
        var baseUrl = (_configuration["App:BaseUrl"] ?? string.Empty).TrimEnd('/');
        var relativeUrl = !string.IsNullOrWhiteSpace(job.ActionUrl)
            ? job.ActionUrl
            : NotificationLinks.NotificationDetail(job.NotificationId);

        var targetUrl = !string.IsNullOrWhiteSpace(baseUrl)
            ? $"{baseUrl}{relativeUrl}"
            : null;

        Guid? lastUserId = null;
        int totalSent = 0;

        while (!ct.IsCancellationRequested)
        {
            var query = context.NotificationRecipients
                .AsNoTracking()
                .Where(nr => nr.NotificationId == job.NotificationId
                             && nr.User.Status == UserStatus.ACTIVE
                             && !string.IsNullOrWhiteSpace(nr.User.Email));

            if (lastUserId.HasValue)
            {
                var cursor = lastUserId.Value;
                query = query.Where(nr => nr.UserId.CompareTo(cursor) > 0);
            }

            var batch = await query
                .OrderBy(nr => nr.UserId)
                .Select(nr => new { nr.UserId, nr.User.Email })
                .Take(BatchSize)
                .ToListAsync(ct);

            if (batch.Count == 0) break;

            var distinctEmails = batch
                .Select(x => x.Email.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            await emailService.SendNotificationBatchEmailAsync(distinctEmails, job.Title, job.Message, targetUrl, ct);

            totalSent += distinctEmails.Count;
            lastUserId = batch[^1].UserId;

            if (batch.Count < BatchSize) break;
        }

        _logger.LogInformation(
            "Hoàn tất gửi email cho thông báo {NotificationId} tới {TotalSent} người dùng.",
            job.NotificationId, totalSent);
    }
}