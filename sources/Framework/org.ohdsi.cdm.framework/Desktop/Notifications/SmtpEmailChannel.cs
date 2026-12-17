using System.Net;
using System.Net.Mail;

namespace org.ohdsi.cdm.framework.desktop.Notifications
{
    /// <summary>
    /// A way of delivering a notification. Email (SMTP) is the only implementation today; a Teams /
    /// Slack / SNS channel can be added by implementing this interface and passing it to
    /// <see cref="Notifier.Configure"/>.
    /// </summary>
    public interface INotificationChannel
    {
        void Send(IReadOnlyCollection<string> recipients, string subject, string body);
    }

    public sealed class SmtpEmailChannel(NotificationSettings settings) : INotificationChannel
    {
        private readonly NotificationSettings _settings = settings;

        public void Send(IReadOnlyCollection<string> recipients, string subject, string body)
        {
            using var message = new MailMessage
            {
                From = new MailAddress(_settings.From!),
                Subject = subject,
                Body = body,
                IsBodyHtml = false
            };

            foreach (var recipient in recipients)
                message.To.Add(recipient);

            // SmtpClient instances are not thread-safe - one per send (notifications are rare).
            using var client = new SmtpClient(_settings.SmtpHost, _settings.SmtpPort)
            {
                EnableSsl = _settings.SmtpEnableSsl,
                Timeout = Math.Max(1, _settings.SmtpTimeoutSeconds) * 1000,
                DeliveryMethod = SmtpDeliveryMethod.Network
            };

            if (!string.IsNullOrEmpty(_settings.SmtpUser))
                client.Credentials = new NetworkCredential(_settings.SmtpUser, _settings.SmtpPassword);

            client.Send(message);
        }
    }
}
