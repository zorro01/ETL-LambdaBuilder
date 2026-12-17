using System.Net.Mail;

namespace org.ohdsi.cdm.framework.desktop.Notifications
{
    /// <summary>
    /// Who gets notified about ETL issues, and how (SMTP). Works with any SMTP relay: AWS SES SMTP
    /// interface, Office 365, an internal relay, etc.
    /// </summary>
    public sealed class NotificationSettings
    {
        public const string EnvironmentPrefix = "Notify";

        /// <summary>Support team addresses, e.g. Support_team@Test.com.</summary>
        public List<string> Recipients { get; set; } = [];

        public string? From { get; set; }

        public string? SmtpHost { get; set; }

        public int SmtpPort { get; set; } = 587;

        public string? SmtpUser { get; set; }

        public string? SmtpPassword { get; set; }

        public bool SmtpEnableSsl { get; set; } = true;

        public int SmtpTimeoutSeconds { get; set; } = 15;

        /// <summary>
        /// The same issue (same building + error type + message, ignoring numbers) is only emailed
        /// once per window. 0 disables de-duplication.
        /// </summary>
        public int DedupWindowMinutes { get; set; } = 60;

        /// <summary>Hard cap on emails per rolling hour, so a fleet-wide failure can't flood the team.</summary>
        public int MaxPerHour { get; set; } = 20;

        /// <summary>Optional label shown in the subject, e.g. "PROD" or "UAT".</summary>
        public string? EnvironmentName { get; set; }

        public bool IsEnabled =>
            Recipients.Count > 0
            && !string.IsNullOrWhiteSpace(SmtpHost)
            && !string.IsNullOrWhiteSpace(From);

        /// <summary>
        /// Reads NotifyRecipients, NotifyFrom, NotifySmtpHost, NotifySmtpPort, NotifySmtpUser,
        /// NotifySmtpPassword, NotifySmtpEnableSsl, NotifySmtpTimeoutSeconds, NotifyDedupMinutes,
        /// NotifyMaxPerHour, NotifyEnvironment. Used by AWS Lambda / Azure Functions, and as a
        /// fallback by etl2 for anything not set in appsettings.json.
        /// </summary>
        public static NotificationSettings FromEnvironment()
        {
            var settings = new NotificationSettings();
            settings.ApplyEnvironmentOverrides();
            return settings;
        }

        /// <summary>
        /// Fills any value that is still empty/default from the Notify* environment variables.
        /// </summary>
        public void ApplyEnvironmentOverrides()
        {
            string? Env(string name) => Environment.GetEnvironmentVariable(EnvironmentPrefix + name);

            if (Recipients.Count == 0)
                Recipients = ParseRecipients(Env("Recipients"));

            From ??= NullIfEmpty(Env("From"));
            SmtpHost ??= NullIfEmpty(Env("SmtpHost"));
            SmtpUser ??= NullIfEmpty(Env("SmtpUser"));
            SmtpPassword ??= NullIfEmpty(Env("SmtpPassword"));
            EnvironmentName ??= NullIfEmpty(Env("Environment"));

            if (int.TryParse(Env("SmtpPort"), out var port)) SmtpPort = port;
            if (bool.TryParse(Env("SmtpEnableSsl"), out var ssl)) SmtpEnableSsl = ssl;
            if (int.TryParse(Env("SmtpTimeoutSeconds"), out var timeout)) SmtpTimeoutSeconds = timeout;
            if (int.TryParse(Env("DedupMinutes"), out var dedup)) DedupWindowMinutes = dedup;
            if (int.TryParse(Env("MaxPerHour"), out var max)) MaxPerHour = max;
        }

        /// <summary>
        /// Accepts "a@x.com; b@x.com, c@x.com" (separated by ',' ';' or whitespace). Invalid
        /// addresses are skipped with a console warning rather than breaking start-up.
        /// </summary>
        public static List<string> ParseRecipients(string? value)
        {
            var result = new List<string>();

            if (string.IsNullOrWhiteSpace(value))
                return result;

            foreach (var raw in value.Split(new[] { ',', ';', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                AddRecipient(result, raw);
            }

            return result;
        }

        public static void AddRecipient(List<string> recipients, string? raw)
        {
            var candidate = raw?.Trim().Trim('"', '{', '}', '[', ']');

            if (string.IsNullOrEmpty(candidate))
                return;

            if (!MailAddress.TryCreate(candidate, out var address))
            {
                Console.WriteLine($"[Notifications] Ignoring invalid recipient address: '{candidate}'");
                return;
            }

            if (!recipients.Contains(address.Address, StringComparer.OrdinalIgnoreCase))
                recipients.Add(address.Address);
        }

        private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
    }
}
