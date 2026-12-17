using org.ohdsi.cdm.framework.desktop.Helpers;
using System.Data;
using System.Data.Common;

namespace org.ohdsi.cdm.framework.desktop.DbLayer
{
    /// <summary>
    /// Data access for the central <c>EtlNotification</c> table: an audit trail of every
    /// notification (sent, failed or suppressed) and the shared state used to de-duplicate and
    /// rate-limit notifications across processes (parallel Lambdas, several build machines).
    /// </summary>
    public class DbNotification(string connectionString)
    {
        public const string StatusSent = "Sent";
        public const string StatusFailed = "Failed";

        private readonly string _connectionString = connectionString;

        public void Write(string notificationKey, int? buildingId, int? chunkId, string subject, string recipients,
            string status, string? error)
        {
            const string query =
                "INSERT INTO EtlNotification (NotificationKey, BuildingId, ChunkId, Subject, Recipients, Status, Error, MachineName, SentAt) " +
                "VALUES (@notificationKey, @buildingId, @chunkId, @subject, @recipients, @status, @error, @machineName, @sentAt);";

            using var connection = SqlConnectionHelper.OpenMssqlConnection(_connectionString);
            using var cmd = SqlConnectionHelper.CreateCommand(query, connection);

            AddParameter(cmd, "@notificationKey", DbType.String, notificationKey);
            AddParameter(cmd, "@buildingId", DbType.Int32, buildingId.HasValue ? buildingId.Value : DBNull.Value);
            AddParameter(cmd, "@chunkId", DbType.Int32, chunkId.HasValue ? chunkId.Value : DBNull.Value);
            AddParameter(cmd, "@subject", DbType.String, Truncate(subject, 400));
            AddParameter(cmd, "@recipients", DbType.String, Truncate(recipients, 1000));
            AddParameter(cmd, "@status", DbType.String, status);
            AddParameter(cmd, "@error", DbType.String, string.IsNullOrEmpty(error) ? DBNull.Value : Truncate(error, 4000));
            AddParameter(cmd, "@machineName", DbType.String, Environment.MachineName);
            AddParameter(cmd, "@sentAt", DbType.DateTime, DateTime.UtcNow);

            cmd.ExecuteNonQuery();
        }

        /// <summary>True if this exact issue was already emailed (by any process) since <paramref name="sinceUtc"/>.</summary>
        public bool WasSentSince(string notificationKey, DateTime sinceUtc)
        {
            const string query =
                "SELECT COUNT(*) FROM EtlNotification WHERE NotificationKey = @notificationKey AND Status = @status AND SentAt >= @since";

            using var connection = SqlConnectionHelper.OpenMssqlConnection(_connectionString);
            using var cmd = SqlConnectionHelper.CreateCommand(query, connection);

            AddParameter(cmd, "@notificationKey", DbType.String, notificationKey);
            AddParameter(cmd, "@status", DbType.String, StatusSent);
            AddParameter(cmd, "@since", DbType.DateTime, sinceUtc);

            return Convert.ToInt64(cmd.ExecuteScalar()) > 0;
        }

        /// <summary>Emails sent by all processes since <paramref name="sinceUtc"/> (for the hourly cap).</summary>
        public long CountSentSince(DateTime sinceUtc)
        {
            const string query = "SELECT COUNT(*) FROM EtlNotification WHERE Status = @status AND SentAt >= @since";

            using var connection = SqlConnectionHelper.OpenMssqlConnection(_connectionString);
            using var cmd = SqlConnectionHelper.CreateCommand(query, connection);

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

        private static string Truncate(string value, int max) =>
            string.IsNullOrEmpty(value) || value.Length <= max ? value : value[..max];
    }
}
