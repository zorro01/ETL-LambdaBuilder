using org.ohdsi.cdm.framework.desktop.Enums;
using org.ohdsi.cdm.framework.desktop.Helpers;
using System.Data;
using System.Data.Common;

namespace org.ohdsi.cdm.framework.desktop.DbLayer
{
    /// <summary>
    /// Data access for log events in the central <c>EtlMonitor</c> table.
    ///
    /// Every builder/presentation layer (desktop "etl2" orchestrator, AWS Lambda builder/merge
    /// functions, Azure Functions builder, RunValidation, ...) can use this class - through
    /// <see cref="org.ohdsi.cdm.framework.desktop.Logger"/> - to write Info/Warning/Error events
    /// into ONE shared, queryable table instead of only printing to whatever console/CloudWatch/
    /// Application Insights stream happens to be attached to that particular process.
    ///
    /// The same connection string that is already used for the "Chunk"/"BuildingSettings"
    /// orchestration tables (<see cref="org.ohdsi.cdm.framework.desktop.Settings.BuildingSettings.BuilderConnectionString"/>)
    /// is reused by default, so no new infrastructure is required for the desktop builder. Other
    /// hosts (Lambda/Azure) can opt-in by calling <see cref="Logger.Configure"/> with any reachable
    /// SQL Server/SQLite connection string.
    /// </summary>
    public class DbLog(string connectionString)
    {
        private readonly string _connectionString = connectionString;

        public void Write(LogMessageTypes level, int? buildingId, int? chunkId, long? personId, string source, string message, string exception)
        {
            new DbEtlMonitor(_connectionString).Write(new EtlMonitorEntry
            {
                EventType = "Log",
                BuildingId = buildingId,
                ChunkId = chunkId,
                PersonId = personId,
                Level = level.ToString(),
                Source = EmptyToNull(source),
                Message = EmptyToNull(Truncate(message)),
                Exception = EmptyToNull(Truncate(exception))
            });
        }

        /// <summary>
        /// Convenience reader used by monitoring/alerting scripts, e.g. "show me every error
        /// recorded for this building across every machine/function that touched it".
        /// </summary>
        public IEnumerable<(DateTime CreatedAt, int? ChunkId, string Source, string Message)> GetErrors(int buildingId, int top = 200)
        {
            const string query =
                "SELECT CreatedAt, ChunkId, Source, Message FROM EtlMonitor " +
                "WHERE EventType = @eventType AND BuildingId = @buildingId AND Level = @level " +
                "ORDER BY CreatedAt DESC";

            using var connection = SqlConnectionHelper.OpenMssqlConnection(_connectionString);
            using var cmd = SqlConnectionHelper.CreateCommand(query, connection);
            AddParameter(cmd, "@eventType", DbType.String, "Log");
            AddParameter(cmd, "@buildingId", DbType.Int32, buildingId);
            AddParameter(cmd, "@level", DbType.String, LogMessageTypes.Error.ToString());
            using var reader = cmd.ExecuteReader();

            var count = 0;
            while (reader.Read() && count < top)
            {
                yield return (
                    Convert.ToDateTime(reader["CreatedAt"]),
                    reader["ChunkId"] == DBNull.Value ? null : Convert.ToInt32(reader["ChunkId"]),
                    reader["Source"] == DBNull.Value ? null : reader["Source"].ToString(),
                    reader["Message"] == DBNull.Value ? null : reader["Message"].ToString());
                count++;
            }
        }

        private static void AddParameter(DbCommand cmd, string name, DbType type, object value)
        {
            var parameter = cmd.CreateParameter();
            parameter.ParameterName = name;
            parameter.DbType = type;
            parameter.Value = value ?? DBNull.Value;
            cmd.Parameters.Add(parameter);
        }

        private static string? EmptyToNull(string value) => string.IsNullOrEmpty(value) ? null : value;

        private static string Truncate(string value) => value.Length > 4000 ? value[..4000] : value;
    }
}
