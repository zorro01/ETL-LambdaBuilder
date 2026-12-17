using org.ohdsi.cdm.framework.desktop.DbLayer;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace org.ohdsi.cdm.framework.desktop.Notifications
{
    /// <summary>
    /// Notifies the support team (e.g. Support_team@Test.com) when the ETL hits an issue.
    ///
    /// It is triggered automatically by every Error-level <see cref="Logger"/> call (exceptions,
    /// unbalanced reconciliation, chunks that give up / time out / fail validation, ...), so call
    /// sites don't need to know about it.
    ///
    /// Guard rails, because the same failure often happens in many places at once (the exception
    /// bubbles through several catch blocks, retries run up to 55 times, hundreds of Lambdas run in
    /// parallel):
    ///  - de-duplication: the same issue (building + error type + message with numbers ignored) is
    ///    emailed at most once per <see cref="NotificationSettings.DedupWindowMinutes"/>;
    ///  - rate limit: at most <see cref="NotificationSettings.MaxPerHour"/> emails per rolling hour;
    ///  - both are enforced in-process and, when the central database is configured, across all
    ///    processes through the <c>EtlMonitor</c> table (which is also the audit trail);
    ///  - suppressed notifications are counted and mentioned in the next email;
    ///  - secrets (passwords, keys, tokens) are masked before anything is sent;
    ///  - a notification failure is printed to the console and never thrown.
    /// </summary>
    public static class Notifier
    {
        private const int MaxDetailsLength = 20000;

        private static readonly object Sync = new();
        private static readonly Dictionary<string, DateTime> LastSentByKey = [];
        private static readonly List<DateTime> SentInLastHour = [];
        private static NotificationSettings _settings = new();
        private static INotificationChannel? _channel;
        private static int _suppressed;

        // Prevents re-entrance if anything used while notifying logs an error itself.
        [ThreadStatic]
        private static bool _notifying;

        private static readonly Regex SecretAssignment = new(
            @"(?<name>\w*(?:password|passwd|pwd|secret|accountkey|apikey|api_key|token|sig)\w*)(?<sep>\s*[=:]\s*)(?<value>[^;\s'""&,]+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex AwsAccessKeyId = new(@"\b(?:AKIA|ASIA)[0-9A-Z]{16}\b", RegexOptions.Compiled);

        private static readonly Regex Numbers = new(@"\d+", RegexOptions.Compiled);

        public static bool IsEnabled
        {
            get
            {
                lock (Sync)
                {
                    return _channel != null && _settings.Recipients.Count > 0;
                }
            }
        }

        /// <summary>
        /// Call once at start-up. With no recipients / SMTP host / From address, notifications are
        /// disabled and everything else keeps working exactly as before.
        /// </summary>
        public static void Configure(NotificationSettings? settings, INotificationChannel? channel = null)
        {
            lock (Sync)
            {
                _settings = settings ?? new NotificationSettings();
                _channel = channel ?? (_settings.IsEnabled ? new SmtpEmailChannel(_settings) : null);
                LastSentByKey.Clear();
                SentInLastHour.Clear();
                _suppressed = 0;
            }

            Console.WriteLine(IsEnabled
                ? $"[Notifications] enabled -> {string.Join(", ", _settings.Recipients)}"
                : "[Notifications] disabled (set recipients, SMTP host and From address to enable)");
        }

        /// <summary>
        /// Notify the support team about an issue. Safe to call from anywhere, any thread; never throws.
        /// </summary>
        /// <param name="title">Short description; also the basis of de-duplication.</param>
        /// <param name="details">Full details (exception text, counts, ...).</param>
        /// <param name="errorType">Exception type, if any (part of the de-duplication key).</param>
        public static void NotifyIssue(string title, string? details = null, int? buildingId = null, int? chunkId = null,
            string? source = null, string? errorType = null)
        {
            if (_notifying || !IsEnabled)
                return;

            _notifying = true;
            try
            {
                NotifyCore(title ?? string.Empty, details, buildingId, chunkId, source, errorType);
            }
            catch (Exception e)
            {
                Console.WriteLine($"[Notifications] could not notify: {e.Message}");
            }
            finally
            {
                _notifying = false;
            }
        }

        private static void NotifyCore(string title, string? details, int? buildingId, int? chunkId, string? source,
            string? errorType)
        {
            NotificationSettings settings;
            INotificationChannel channel;
            var now = DateTime.UtcNow;
            var key = BuildKey(buildingId, errorType, title);
            int suppressedBefore;

            lock (Sync)
            {
                settings = _settings;
                channel = _channel!;

                SentInLastHour.RemoveAll(t => now - t > TimeSpan.FromHours(1));

                if (IsDuplicate(settings, key, now) || IsOverHourlyCap(settings))
                {
                    _suppressed++;
                    return;
                }

                // Reserve the slot before sending so parallel threads hitting the same issue don't both send.
                LastSentByKey[key] = now;
                SentInLastHour.Add(now);
                suppressedBefore = _suppressed;
                _suppressed = 0;
            }

            var connectionString = Logger.ConnectionString;
            var db = string.IsNullOrWhiteSpace(connectionString) ? null : new DbNotification(connectionString);

            if (db != null && AlreadyHandledByAnotherProcess(db, settings, key, now))
            {
                lock (Sync)
                {
                    SentInLastHour.Remove(now);
                    _suppressed += suppressedBefore + 1;
                }

                return;
            }

            var subject = BuildSubject(settings, title, buildingId, chunkId);
            var body = BuildBody(settings, title, details, buildingId, chunkId, source, suppressedBefore, now);
            var recipients = string.Join(";", settings.Recipients);

            var status = DbNotification.StatusSent;
            string? error = null;

            try
            {
                channel.Send(settings.Recipients, subject, body);
                Console.WriteLine($"[Notifications] sent '{subject}' to {recipients}");
            }
            catch (Exception e)
            {
                status = DbNotification.StatusFailed;
                error = e.Message;
                Console.WriteLine($"[Notifications] FAILED to send '{subject}' to {recipients}: {e.Message}");

                // Let the next occurrence try again instead of being de-duplicated against a failed send.
                lock (Sync)
                {
                    LastSentByKey.Remove(key);
                    SentInLastHour.Remove(now);
                    _suppressed += suppressedBefore;
                }
            }

            try
            {
                db?.Write(key, buildingId, chunkId, subject, recipients, status, error);
            }
            catch
            {
                // audit table missing / DB unreachable - the console line above is the record
            }
        }

        private static bool IsDuplicate(NotificationSettings settings, string key, DateTime now)
        {
            return settings.DedupWindowMinutes > 0
                   && LastSentByKey.TryGetValue(key, out var last)
                   && now - last < TimeSpan.FromMinutes(settings.DedupWindowMinutes);
        }

        private static bool IsOverHourlyCap(NotificationSettings settings)
        {
            return settings.MaxPerHour > 0 && SentInLastHour.Count >= settings.MaxPerHour;
        }

        private static bool AlreadyHandledByAnotherProcess(DbNotification db, NotificationSettings settings, string key,
            DateTime now)
        {
            try
            {
                if (settings.DedupWindowMinutes > 0
                    && db.WasSentSince(key, now.AddMinutes(-settings.DedupWindowMinutes)))
                    return true;

                if (settings.MaxPerHour > 0 && db.CountSentSince(now.AddHours(-1)) >= settings.MaxPerHour)
                    return true;
            }
            catch
            {
                // table missing / DB unreachable: rely on in-process de-duplication only
            }

            return false;
        }

        /// <summary>
        /// Same building + same error type + same message (numbers ignored, so "ChunkId=5" and
        /// "ChunkId=6" are the same issue) => same key.
        /// </summary>
        internal static string BuildKey(int? buildingId, string? errorType, string title)
        {
            var normalized = Numbers.Replace(title, "#");
            if (normalized.Length > 300)
                normalized = normalized[..300];

            var input = $"{buildingId}|{errorType}|{normalized}";
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input)));
        }

        internal static string Redact(string? text)
        {
            if (string.IsNullOrEmpty(text))
                return string.Empty;

            var redacted = SecretAssignment.Replace(text, m => $"{m.Groups["name"].Value}{m.Groups["sep"].Value}***");
            return AwsAccessKeyId.Replace(redacted, "***");
        }

        private static string BuildSubject(NotificationSettings settings, string title, int? buildingId, int? chunkId)
        {
            var environment = string.IsNullOrWhiteSpace(settings.EnvironmentName) ? "" : $" {settings.EnvironmentName}";
            var scope = (buildingId.HasValue ? $" | BuildingId={buildingId}" : "") + (chunkId.HasValue ? $" | ChunkId={chunkId}" : "");

            var firstLine = Redact(title).Replace("\r", " ").Replace("\n", " ").Replace("\t", " ").Trim();
            if (firstLine.Length > 120)
                firstLine = firstLine[..120] + "...";

            // Mail subjects must not contain line breaks.
            return $"[CDM ETL{environment}] Issue: {firstLine}{scope}";
        }

        private static string BuildBody(NotificationSettings settings, string title, string? details, int? buildingId,
            int? chunkId, string? source, int suppressed, DateTime now)
        {
            var sb = new StringBuilder();
            sb.AppendLine("An issue was detected in the CDM ETL pipeline.");
            sb.AppendLine();
            sb.AppendLine($"Time (UTC):   {now:yyyy-MM-dd HH:mm:ss}");
            if (!string.IsNullOrWhiteSpace(settings.EnvironmentName))
                sb.AppendLine($"Environment:  {settings.EnvironmentName}");
            sb.AppendLine($"Machine:      {Environment.MachineName}");
            sb.AppendLine($"BuildingId:   {(buildingId.HasValue ? buildingId.ToString() : "-")}");
            sb.AppendLine($"ChunkId:      {(chunkId.HasValue ? chunkId.ToString() : "-")}");
            sb.AppendLine($"Source:       {(string.IsNullOrWhiteSpace(source) ? "-" : source)}");
            sb.AppendLine();
            sb.AppendLine("Issue:");
            sb.AppendLine(Redact(title));

            if (!string.IsNullOrWhiteSpace(details) && details != title)
            {
                var text = Redact(details);
                if (text.Length > MaxDetailsLength)
                    text = text[..MaxDetailsLength] + Environment.NewLine + "... (truncated, see EtlMonitor for the full text)";

                sb.AppendLine();
                sb.AppendLine("Details:");
                sb.AppendLine(text);
            }

            if (suppressed > 0)
            {
                sb.AppendLine();
                sb.AppendLine($"Note: {suppressed} other notification(s) were suppressed since the last email " +
                              "(duplicates or hourly limit). See EtlMonitor for every occurrence.");
            }

            sb.AppendLine();
            sb.AppendLine("Where to look (central builder database):");
            if (buildingId.HasValue)
            {
                sb.AppendLine($"  SELECT * FROM EtlMonitor WHERE EventType = 'Log' AND BuildingId = {buildingId} AND Level = 'Error' ORDER BY CreatedAt DESC;");
                sb.AppendLine($"  SELECT * FROM EtlMonitor WHERE EventType = 'Reconciliation' AND BuildingId = {buildingId} AND IsBalanced = 0 ORDER BY CreatedAt DESC;");
            }
            else
            {
                sb.AppendLine("  SELECT * FROM EtlMonitor WHERE EventType = 'Log' AND Level = 'Error' ORDER BY CreatedAt DESC;");
            }

            sb.AppendLine();
            sb.AppendLine(settings.DedupWindowMinutes > 0
                ? $"This message was generated automatically. The same issue is emailed at most once every {settings.DedupWindowMinutes} minutes."
                : "This message was generated automatically.");

            return sb.ToString();
        }
    }
}
