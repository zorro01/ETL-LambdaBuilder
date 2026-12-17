using org.ohdsi.cdm.framework.common.DataQuality;
using org.ohdsi.cdm.framework.desktop.Helpers;
using System.Data;
using System.Data.Common;
using System.Globalization;

namespace org.ohdsi.cdm.framework.desktop.DbLayer
{
    /// <summary>
    /// Data access for the central <c>EtlDataQuality</c> table (intermediate data quality results).
    /// Same database as EtlLog / EtlReconciliation / EtlNotification.
    /// </summary>
    public class DbDataQuality(string connectionString)
    {
        private readonly string _connectionString = connectionString;

        public void Write(DataQualityResult r)
        {
            const string query =
                "INSERT INTO EtlDataQuality (BuildingId, ChunkId, SliceId, Attempt, Stage, CheckId, TableName, CheckName, Severity, " +
                "TotalCount, FailedCount, FailedPercent, ThresholdPercent, Status, SamplePersonIds, MachineName, CreatedAt) " +
                "VALUES (@buildingId, @chunkId, @sliceId, @attempt, @stage, @checkId, @tableName, @checkName, @severity, " +
                "@totalCount, @failedCount, @failedPercent, @thresholdPercent, @status, @samplePersonIds, @machineName, @createdAt);";

            using var connection = SqlConnectionHelper.OpenMssqlConnection(_connectionString);
            using var cmd = SqlConnectionHelper.CreateCommand(query, connection);

            AddParameter(cmd, "@buildingId", DbType.Int32, r.BuildingId.HasValue ? r.BuildingId.Value : DBNull.Value);
            AddParameter(cmd, "@chunkId", DbType.Int32, r.ChunkId.HasValue ? r.ChunkId.Value : DBNull.Value);
            AddParameter(cmd, "@sliceId", DbType.String, string.IsNullOrEmpty(r.SliceId) ? DBNull.Value : r.SliceId);
            AddParameter(cmd, "@attempt", DbType.Int32, r.Attempt.HasValue ? r.Attempt.Value : DBNull.Value);
            AddParameter(cmd, "@stage", DbType.String, r.Stage);
            AddParameter(cmd, "@checkId", DbType.String, r.Check.Id);
            AddParameter(cmd, "@tableName", DbType.String, r.Check.Table);
            AddParameter(cmd, "@checkName", DbType.String, r.Check.Name);
            AddParameter(cmd, "@severity", DbType.String, r.Check.Severity.ToString());
            AddParameter(cmd, "@totalCount", DbType.Int64, r.TotalCount);
            AddParameter(cmd, "@failedCount", DbType.Int64, r.FailedCount);
            AddParameter(cmd, "@failedPercent", DbType.Double, Math.Round(r.FailedPercent, 4));
            AddParameter(cmd, "@thresholdPercent", DbType.Double, r.ThresholdPercent);
            AddParameter(cmd, "@status", DbType.String, r.Status.ToString());
            AddParameter(cmd, "@samplePersonIds", DbType.String,
                r.SamplePersonIds.Count == 0 ? DBNull.Value : string.Join(",", r.SamplePersonIds));
            AddParameter(cmd, "@machineName", DbType.String, Environment.MachineName);
            AddParameter(cmd, "@createdAt", DbType.DateTime, DateTime.UtcNow);

            cmd.ExecuteNonQuery();
        }

        /// <summary>
        /// Failed (Error-severity, over threshold) checks recorded for a building, aggregated per check:
        /// "CheckId: failed/total in N batch(es)". Empty when everything passed.
        /// </summary>
        public List<string> GetFailedChecks(int buildingId)
        {
            const string query =
                "SELECT CheckId, SUM(FailedCount) AS Failed, SUM(TotalCount) AS Total, COUNT(*) AS Batches " +
                "FROM EtlDataQuality WHERE BuildingId = @buildingId AND Status = @status " +
                "GROUP BY CheckId ORDER BY CheckId";

            using var connection = SqlConnectionHelper.OpenMssqlConnection(_connectionString);
            using var cmd = SqlConnectionHelper.CreateCommand(query, connection);
            AddParameter(cmd, "@buildingId", DbType.Int32, buildingId);
            AddParameter(cmd, "@status", DbType.String, DataQualityStatus.Fail.ToString());

            var result = new List<string>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                result.Add(string.Format(CultureInfo.InvariantCulture, "{0}: {1}/{2} records in {3} batch(es)",
                    reader["CheckId"], reader["Failed"], reader["Total"], reader["Batches"]));
            }

            return result;
        }

        private static void AddParameter(DbCommand cmd, string name, DbType type, object value)
        {
            var parameter = cmd.CreateParameter();
            parameter.ParameterName = name;
            parameter.DbType = type;
            parameter.Value = value ?? DBNull.Value;
            cmd.Parameters.Add(parameter);
        }
    }
}
