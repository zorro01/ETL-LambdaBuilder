using org.ohdsi.cdm.framework.common.DataQuality;
using org.ohdsi.cdm.framework.desktop.DbLayer;
using org.ohdsi.cdm.framework.desktop.Enums;

namespace org.ohdsi.cdm.framework.desktop
{
    /// <summary>
    /// Reports intermediate data quality results:
    ///  - one summary line per chunk part (Info, or Warning when anything is off);
    ///  - each failed Error-severity check as an Error (=> EtlMonitor + support-team notification);
    ///  - each failed Warning-severity check as a Warning;
    ///  - every check that found at least one bad record as a row in EtlMonitor.
    /// Never throws.
    /// </summary>
    public static class DataQualityReporter
    {
        public static void Report(IReadOnlyList<DataQualityResult> results, int? buildingId, int? chunkId, string? sliceId,
            string source)
        {
            if (results == null || results.Count == 0)
                return;

            try
            {
                var failed = results.Where(r => r.Status == DataQualityStatus.Fail).ToList();
                var warnings = results.Where(r => r.Status == DataQualityStatus.Warn).ToList();

                Logger.Write(
                    failed.Count + warnings.Count == 0 ? LogMessageTypes.Info : LogMessageTypes.Warning,
                    $"Data quality ({ChunkDataQualityChecker.Stage}) slice={sliceId}: {results.Count} checks, " +
                    $"{failed.Count} failed, {warnings.Count} warning(s)" +
                    (failed.Count + warnings.Count > 0
                        ? " | " + string.Join(", ", failed.Concat(warnings).Select(r => r.Check.Id))
                        : ""),
                    chunkId, buildingId, source: source);

                foreach (var r in failed)
                    Logger.Write(LogMessageTypes.Error, r.Describe(), chunkId, buildingId, source: source);

                foreach (var r in warnings)
                    Logger.Write(LogMessageTypes.Warning, r.Describe(), chunkId, buildingId, source: source);
            }
            catch (Exception e)
            {
                Console.WriteLine($"[DataQuality] could not report check results: {e.Message}");
            }

            var connectionString = Logger.ConnectionString;
            if (string.IsNullOrWhiteSpace(connectionString))
                return;

            try
            {
                var db = new DbDataQuality(connectionString);

                // Only checks that found something: keeps the table small (one row per problem per batch).
                foreach (var r in results.Where(r => r.FailedCount > 0))
                    db.Write(r);
            }
            catch (Exception e)
            {
                Console.WriteLine($"[DataQuality] could not persist structured results to EtlMonitor: {e.Message}");
            }
        }
    }
}
