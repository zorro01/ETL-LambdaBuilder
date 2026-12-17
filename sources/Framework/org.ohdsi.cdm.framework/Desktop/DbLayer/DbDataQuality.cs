using org.ohdsi.cdm.framework.common.DataQuality;
using org.ohdsi.cdm.framework.desktop.Helpers;
using System.Data;
using System.Data.Common;
using System.Globalization;

namespace org.ohdsi.cdm.framework.desktop.DbLayer
{
    /// <summary>
    /// Data access for data-quality events in the shared EtlMonitor table.
    /// </summary>
    public class DbDataQuality(string connectionString)
    {
        private readonly string _connectionString = connectionString;

        public void Write(DataQualityResult r)
        {
            new DbEtlMonitor(_connectionString).Write(new EtlMonitorEntry
            {
                EventType = "DataQuality",
                BuildingId = r.BuildingId,
                ChunkId = r.ChunkId,
                SliceId = r.SliceId,
                Attempt = r.Attempt,
                Stage = r.Stage,
                Severity = r.Check.Severity.ToString(),
                Status = r.Status.ToString(),
                Message = r.Check.Description,
                TableName = r.Check.Table,
                CheckName = r.Check.Name,
                CheckId = r.Check.Id,
                Pattern = r.Check.Pattern,
                TotalCount = r.TotalCount,
                FailedCount = r.FailedCount,
                FailedPercent = Math.Round(r.FailedPercent, 4),
                ThresholdPercent = r.ThresholdPercent,
                SampleIds = r.SamplePersonIds.Count == 0 ? null : string.Join(",", r.SamplePersonIds)
            });
        }

        /// <summary>
        /// Failed (Error-severity, over threshold) checks recorded for a building, aggregated per check:
        /// "CheckId: failed/total in N batch(es)". Empty when everything passed.
        /// </summary>
        public List<string> GetFailedChecks(int buildingId)
        {
            const string query =
                "SELECT CheckId, SUM(FailedCount) AS Failed, SUM(TotalCount) AS Total, COUNT(*) AS Batches " +
                "FROM EtlMonitor WHERE EventType = @eventType AND BuildingId = @buildingId AND Status = @status " +
                "GROUP BY CheckId ORDER BY CheckId";

            using var connection = SqlConnectionHelper.OpenMssqlConnection(_connectionString);
            using var cmd = SqlConnectionHelper.CreateCommand(query, connection);
            AddParameter(cmd, "@eventType", DbType.String, "DataQuality");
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
