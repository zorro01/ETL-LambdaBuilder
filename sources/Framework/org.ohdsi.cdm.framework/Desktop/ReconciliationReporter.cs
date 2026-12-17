using org.ohdsi.cdm.framework.Common.Utility.Validation;
using org.ohdsi.cdm.framework.desktop.DbLayer;
using org.ohdsi.cdm.framework.desktop.Enums;

namespace org.ohdsi.cdm.framework.desktop
{
    /// <summary>
    /// Reports a <see cref="ReconciliationResult"/>:
    ///  - always to the console / EtlLog through <see cref="Logger"/> (Info when balanced, Error when not);
    ///  - best effort to the central <c>EtlReconciliation</c> table (same connection as EtlLog) so
    ///    every balance check, balanced or not, is auditable per building / chunk / slice / attempt.
    /// Reporting never throws: a reporting problem must not break the ETL.
    /// </summary>
    public static class ReconciliationReporter
    {
        public static void Report(ReconciliationResult result, string source)
        {
            try
            {
                Logger.Write(
                    result.IsBalanced ? LogMessageTypes.Info : LogMessageTypes.Error,
                    result.Describe(),
                    result.ChunkId,
                    result.BuildingId,
                    source: source);
            }
            catch
            {
                // never break the ETL because of reporting
            }

            var connectionString = Logger.ConnectionString;
            if (string.IsNullOrWhiteSpace(connectionString))
                return;

            try
            {
                new DbReconciliation(connectionString).Write(result);
            }
            catch
            {
                // table missing / DB unreachable - already printed above
            }
        }
    }
}
