using org.ohdsi.cdm.framework.desktop.Enums;
using org.ohdsi.cdm.framework.desktop.Helpers;
using System.Data;
using System.Data.Common;

namespace org.ohdsi.cdm.framework.desktop.DbLayer
{
    /// <summary>
    /// Data access for the central <c>EtlLog</c> table.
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
            const string query =
                "INSERT INTO EtlLog (BuildingId, ChunkId, PersonId, Level, Source, Message, Exception, MachineName, CreatedAt) " +
                "VALUES (@buildingId, @chunkId, @personId, @level, @source, @message, @exception, @machineName, @createdAt);";

            using var connection = SqlConnectionHelper.OpenMssqlConnection(_connectionString);
            using var cmd = SqlConnectionHelper.CreateCommand(query, connection);

            AddParameter(cmd, "@buildingId", DbType.Int32, buildingId.HasValue ? buildingId.Value : DBNull.Value);
            AddParameter(cmd, "@chunkId", DbType.Int32, chunkId.HasValue ? chunkId.Value : DBNull.Value);
            AddParameter(cmd, "@personId", DbType.Int64, personId.HasValue ? personId.Value : DBNull.Value);
            AddParameter(cmd, "@level", DbType.String, level.ToString());
            AddParameter(cmd, "@source", DbType.String, string.IsNullOrEmpty(source) ? DBNull.Value : source);
            AddParameter(cmd, "@message", DbType.String, string.IsNullOrEmpty(message) ? DBNull.Value : Truncate(message));
            AddParameter(cmd, "@exception", DbType.String, string.IsNullOrEmpty(exception) ? DBNull.Value : Truncate(exception));
            AddParameter(cmd, "@machineName", DbType.String, Environment.MachineName);
            AddParameter(cmd, "@createdAt", DbType.DateTime, DateTime.UtcNow);

            cmd.ExecuteNonQuery();
        }

        /// <summary>
        /// Convenience reader used by monitoring/alerting scripts, e.g. "show me every error
        /// recorded for this building across every machine/function that touched it".
        /// </summary>
        public IEnumerable<(DateTime CreatedAt, int? ChunkId, string Source, string Message)> GetErrors(int buildingId, int top = 200)
        {
            var query =
                $"SELECT CreatedAt, ChunkId, Source, Message FROM EtlLog " +
                $"WHERE BuildingId = {buildingId} AND Level = '{LogMessageTypes.Error}' " +
                $"ORDER BY CreatedAt DESC";

            using var connection = SqlConnectionHelper.OpenMssqlConnection(_connectionString);
            using var cmd = SqlConnectionHelper.CreateCommand(query, connection);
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

        private static string Truncate(string value) => value.Length > 4000 ? value[..4000] : value;
    }
}
