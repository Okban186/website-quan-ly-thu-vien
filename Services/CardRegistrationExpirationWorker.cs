using Microsoft.EntityFrameworkCore;
using WebsiteQuanLyThuVien.Data;
using WebsiteQuanLyThuVien.Enums;

namespace WebsiteQuanLyThuVien.Services;

public class CardRegistrationExpirationWorker : BackgroundService
{
    private const int ResubmitMaxDays = 30;
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(1);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<CardRegistrationExpirationWorker> _logger;

    public CardRegistrationExpirationWorker(
        IServiceScopeFactory scopeFactory,
        ILogger<CardRegistrationExpirationWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ExpireOverdueRegistrationsAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Lỗi khi quét hết hạn hồ sơ đăng ký thẻ.");
            }

            try
            {
                await Task.Delay(CheckInterval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task ExpireOverdueRegistrationsAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var nowUtc = DateTime.UtcNow;
        var deadlineUtc = nowUtc.AddDays(-ResubmitMaxDays);

        var updated = await context.CardRegistrations
            .Where(r => (r.Status == CardRegistrationStatus.REJECTED || r.Status == CardRegistrationStatus.PENDING || r.Status == CardRegistrationStatus.WAITING_FOR_INFORMATION)
                        && (r.ReviewedAt ?? r.UpdatedAt) <= deadlineUtc)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(r => r.Status, CardRegistrationStatus.EXPIRED)
                .SetProperty(r => r.RegistrationTokenRevokedAt, nowUtc)
                .SetProperty(r => r.UpdatedAt, nowUtc), ct);

        if (updated > 0)
        {
            _logger.LogInformation("Đã tự động chuyển {Count} hồ sơ đăng ký thẻ quá 30 ngày sang EXPIRED.", updated);
        }
    }
}