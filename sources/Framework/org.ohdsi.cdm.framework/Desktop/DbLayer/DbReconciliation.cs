using org.ohdsi.cdm.framework.Common.Utility.Validation;
using org.ohdsi.cdm.framework.desktop.Helpers;
using System.Data;
using System.Data.Common;

namespace org.ohdsi.cdm.framework.desktop.DbLayer
{
    /// <summary>
    /// Data access for the central <c>EtlReconciliation</c> table (one row per balance check).
    /// Lives in the same database as <c>EtlLog</c>, <c>Chunk</c> and <c>BuildingSettings</c>.
    /// </summary>
    public class DbReconciliation(string connectionString)
    {
        private readonly string _connectionString = connectionString;

        public void Write(ReconciliationResult r)
        {
            const string query =
                "INSERT INTO EtlReconciliation (BuildingId, ChunkId, SliceId, Attempt, Stage, InputCount, SuccessCount, FailedCount, " +
                "SuccessRowCount, FailedRowCount, OverlapCount, UnaccountedCount, UnexpectedCount, PendingCount, IsBalanced, " +
                "SampleUnaccountedIds, MachineName, CreatedAt) " +
                "VALUES (@buildingId, @chunkId, @sliceId, @attempt, @stage, @inputCount, @successCount, @failedCount, " +
                "@successRowCount, @failedRowCount, @overlapCount, @unaccountedCount, @unexpectedCount, @pendingCount, @isBalanced, " +
                "@sampleUnaccountedIds, @machineName, @createdAt);";

            using var connection = SqlConnectionHelper.OpenMssqlConnection(_connectionString);
            using var cmd = SqlConnectionHelper.CreateCommand(query, connection);

            AddParameter(cmd, "@buildingId", DbType.Int32, r.BuildingId.HasValue ? r.BuildingId.Value : DBNull.Value);
            AddParameter(cmd, "@chunkId", DbType.Int32, r.ChunkId.HasValue ? r.ChunkId.Value : DBNull.Value);
            AddParameter(cmd, "@sliceId", DbType.String, string.IsNullOrEmpty(r.SliceId) ? DBNull.Value : r.SliceId);
            AddParameter(cmd, "@attempt", DbType.Int32, r.Attempt.HasValue ? r.Attempt.Value : DBNull.Value);
            AddParameter(cmd, "@stage", DbType.String, r.Stage.ToString());
            AddParameter(cmd, "@inputCount", DbType.Int64, r.InputCount);
            AddParameter(cmd, "@successCount", DbType.Int64, r.SuccessCount);
            AddParameter(cmd, "@failedCount", DbType.Int64, r.FailedCount);
            AddParameter(cmd, "@successRowCount", DbType.Int64, r.SuccessRowCount);
            AddParameter(cmd, "@failedRowCount", DbType.Int64, r.FailedRowCount);
            AddParameter(cmd, "@overlapCount", DbType.Int64, r.OverlapCount);
            AddParameter(cmd, "@unaccountedCount", DbType.Int64, r.UnaccountedCount);
            AddParameter(cmd, "@unexpectedCount", DbType.Int64, r.UnexpectedCount);
            AddParameter(cmd, "@pendingCount", DbType.Int64, r.PendingCount);
            AddParameter(cmd, "@isBalanced", DbType.Int32, r.IsBalanced ? 1 : 0);
            AddParameter(cmd, "@sampleUnaccountedIds", DbType.String,
                r.SampleUnaccountedIds.Count == 0 ? DBNull.Value : string.Join(",", r.SampleUnaccountedIds));
            AddParameter(cmd, "@machineName", DbType.String, Environment.MachineName);
            AddParameter(cmd, "@createdAt", DbType.DateTime, DateTime.UtcNow);

            cmd.ExecuteNonQuery();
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
