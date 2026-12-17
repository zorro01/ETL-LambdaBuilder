using org.ohdsi.cdm.framework.desktop.Helpers;
using System.Data;
using System.Data.Common;

namespace org.ohdsi.cdm.framework.desktop.DbLayer
{
    /// <summary>
    /// Data access for notification events in the shared EtlMonitor table.
    /// </summary>
    public class DbNotification(string connectionString)
    {
        public const string StatusSent = "Sent";
        public const string StatusFailed = "Failed";

        private readonly string _connectionString = connectionString;

        public void Write(string notificationKey, int? buildingId, int? chunkId, string subject, string recipients,
            string status, string? error)
        {
            new DbEtlMonitor(_connectionString).Write(new EtlMonitorEntry
            {
                EventType = "Notification",
                BuildingId = buildingId,
                ChunkId = chunkId,
                NotificationKey = notificationKey,
                Subject = Truncate(subject, 400),
                Recipients = Truncate(recipients, 1000),
                Status = status,
                Exception = string.IsNullOrEmpty(error) ? null : Truncate(error, 4000)
            });
        }

        /// <summary>True if this exact issue was already emailed (by any process) since <paramref name="sinceUtc"/>.</summary>
        public bool WasSentSince(string notificationKey, DateTime sinceUtc)
        {
            const string query =
                "SELECT COUNT(*) FROM EtlMonitor WHERE EventType = @eventType AND NotificationKey = @notificationKey " +
                "AND Status = @status AND CreatedAt >= @since";

            using var connection = SqlConnectionHelper.OpenMssqlConnection(_connectionString);
            using var cmd = SqlConnectionHelper.CreateCommand(query, connection);

            AddParameter(cmd, "@eventType", DbType.String, "Notification");
            AddParameter(cmd, "@notificationKey", DbType.String, notificationKey);
            AddParameter(cmd, "@status", DbType.String, StatusSent);
            AddParameter(cmd, "@since", DbType.DateTime, sinceUtc);

            return Convert.ToInt64(cmd.ExecuteScalar()) > 0;
        }

        /// <summary>Emails sent by all processes since <paramref name="sinceUtc"/> (for the hourly cap).</summary>
        public long CountSentSince(DateTime sinceUtc)
        {
            const string query =
                "SELECT COUNT(*) FROM EtlMonitor WHERE EventType = @eventType AND Status = @status AND CreatedAt >= @since";

            using var connection = SqlConnectionHelper.OpenMssqlConnection(_connectionString);
            using var cmd = SqlConnectionHelper.CreateCommand(query, connection);

            AddParameter(cmd, "@eventType", DbType.String, "Notification");
            AddParameter(cmd, "@status", DbType.String, StatusSent);
            AddParameter(cmd, "@since", DbType.DateTime, sinceUtc);

            return Convert.ToInt64(cmd.ExecuteScalar());
        }

        private static void AddParameter(DbCommand cmd, string name, DbType type, object value)
        {
            var parameter = cmd.CreateParameter();
            parameter.ParameterName = name;
            parameter.DbType = type;
            parameter.Value = value ?? DBNull.Value;
            cmd.Parameters.Add(parameter);
        }

        private static string? Truncate(string? value, int max) =>
            string.IsNullOrEmpty(value) || value.Length <= max ? value : value[..max];
    }
}
