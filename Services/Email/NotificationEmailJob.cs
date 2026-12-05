using System.Threading.Channels;

namespace WebsiteQuanLyThuVien.Services.Notifications;

public sealed record NotificationEmailJob(
    Guid NotificationId,
    string Title,
    string Message,
    string? ActionUrl = null);

public interface INotificationEmailQueue
{
    ValueTask EnqueueAsync(NotificationEmailJob job, CancellationToken cancellationToken = default);
    IAsyncEnumerable<NotificationEmailJob> ReadAllAsync(CancellationToken cancellationToken);
}

public class NotificationEmailQueue : INotificationEmailQueue
{
    private readonly Channel<NotificationEmailJob> _channel = Channel.CreateBounded<NotificationEmailJob>(
        new BoundedChannelOptions(200)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false
        });

    public ValueTask EnqueueAsync(NotificationEmailJob job, CancellationToken cancellationToken = default)
        => _channel.Writer.WriteAsync(job, cancellationToken);

    public IAsyncEnumerable<NotificationEmailJob> ReadAllAsync(CancellationToken cancellationToken)
        => _channel.Reader.ReadAllAsync(cancellationToken);
}