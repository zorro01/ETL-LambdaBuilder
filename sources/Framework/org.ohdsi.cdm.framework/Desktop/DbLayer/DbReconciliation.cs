using org.ohdsi.cdm.framework.Common.Utility.Validation;

namespace org.ohdsi.cdm.framework.desktop.DbLayer
{
    /// <summary>
    /// Writes reconciliation events to the shared EtlMonitor table.
    /// </summary>
    public class DbReconciliation(string connectionString)
    {
        private readonly string _connectionString = connectionString;

        public void Write(ReconciliationResult r)
        {
            new DbEtlMonitor(_connectionString).Write(new EtlMonitorEntry
            {
                EventType = "Reconciliation",
                BuildingId = r.BuildingId,
                ChunkId = r.ChunkId,
                SliceId = r.SliceId,
                Attempt = r.Attempt,
                Stage = r.Stage.ToString(),
                Status = r.IsBalanced ? "Balanced" : "Unbalanced",
                Message = r.Describe(),
                InputCount = r.InputCount,
                SuccessCount = r.SuccessCount,
                FailedCount = r.FailedCount,
                SuccessRowCount = r.SuccessRowCount,
                FailedRowCount = r.FailedRowCount,
                OverlapCount = r.OverlapCount,
                UnaccountedCount = r.UnaccountedCount,
                UnexpectedCount = r.UnexpectedCount,
                PendingCount = r.PendingCount,
                IsBalanced = r.IsBalanced ? 1 : 0,
                SampleIds = r.SampleUnaccountedIds.Count == 0 ? null : string.Join(",", r.SampleUnaccountedIds)
            });
        }
    }
}
