using Cleanuparr.Persistence.Models.Configuration.Notification;

namespace Cleanuparr.Infrastructure.Features.Notifications.Email;

public interface IEmailProxy
{
    Task SendNotification(EmailPayload payload, EmailConfig config);
}
