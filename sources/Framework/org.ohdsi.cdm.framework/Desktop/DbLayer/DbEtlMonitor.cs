using org.ohdsi.cdm.framework.desktop.Helpers;
using System.Data;

namespace org.ohdsi.cdm.framework.desktop.DbLayer
{
    /// <summary>
    /// Append-only event store for ETL load state, metadata, logs, reconciliation,
    /// notifications, and data-quality results.
    /// </summary>
    public sealed class DbEtlMonitor(string connectionString)
    {
        private readonly string _connectionString = connectionString;

        private static readonly string[] Columns =
        [
            "[EventType]", "[BuildingId]", "[ChunkId]", "[PersonId]", "[SliceId]", "[Attempt]", "[Stage]",
            "[Level]", "[Severity]", "[Status]", "[Source]", "[Message]", "[Exception]", "[TableName]",
            "[CheckName]", "[CheckId]", "[Pattern]", "[TotalCount]", "[FailedCount]", "[FailedPercent]",
            "[ThresholdPercent]", "[InputCount]", "[SuccessCount]", "[SuccessRowCount]", "[FailedRowCount]",
            "[OverlapCount]", "[UnaccountedCount]", "[UnexpectedCount]", "[PendingCount]", "[IsBalanced]",
            "[SampleIds]", "[NotificationKey]", "[Subject]", "[Recipients]", "[MachineName]", "[CreatedAt]"
        ];

        public void Write(EtlMonitorEntry entry)
        {
            var values = new object?[]
            {
                entry.EventType, entry.BuildingId, entry.ChunkId, entry.PersonId, entry.SliceId,
                entry.Attempt, entry.Stage, entry.Level, entry.Severity, entry.Status, entry.Source,
                entry.Message, entry.Exception, entry.TableName, entry.CheckName, entry.CheckId,
                entry.Pattern, entry.TotalCount, entry.FailedCount, entry.FailedPercent,
                entry.ThresholdPercent, entry.InputCount, entry.SuccessCount, entry.SuccessRowCount,
                entry.FailedRowCount, entry.OverlapCount, entry.UnaccountedCount,
                entry.UnexpectedCount, entry.PendingCount, entry.IsBalanced, entry.SampleIds,
                entry.NotificationKey, entry.Subject, entry.Recipients, Environment.MachineName,
                DateTime.UtcNow
            };

            var parameters = Enumerable.Range(0, values.Length).Select(i => $"@p{i}").ToArray();
            var query = $"INSERT INTO EtlMonitor ({string.Join(", ", Columns)}) " +
                        $"VALUES ({string.Join(", ", parameters)});";

            using var connection = SqlConnectionHelper.OpenMssqlConnection(_connectionString);
            using var cmd = SqlConnectionHelper.CreateCommand(query, connection);

            for (var i = 0; i < values.Length; i++)
            {
                var parameter = cmd.CreateParameter();
                parameter.ParameterName = parameters[i];
                parameter.Value = values[i] ?? DBNull.Value;
                parameter.DbType = values[i] switch
                {
                    int => DbType.Int32,
                    long => DbType.Int64,
                    double => DbType.Double,
                    DateTime => DbType.DateTime,
                    _ => DbType.String
                };
                cmd.Parameters.Add(parameter);
            }

            cmd.ExecuteNonQuery();
        }
    }

    public sealed class EtlMonitorEntry
    {
        public required string EventType { get; init; }
        public int? BuildingId { get; init; }
        public int? ChunkId { get; init; }
        public long? PersonId { get; init; }
        public string? SliceId { get; init; }
        public int? Attempt { get; init; }
        public string? Stage { get; init; }
        public string? Level { get; init; }
        public string? Severity { get; init; }
        public string? Status { get; init; }
        public string? Source { get; init; }
        public string? Message { get; init; }
        public string? Exception { get; init; }
        public string? TableName { get; init; }
        public string? CheckName { get; init; }
        public string? CheckId { get; init; }
        public string? Pattern { get; init; }
        public long? TotalCount { get; init; }
        public long? FailedCount { get; init; }
        public double? FailedPercent { get; init; }
        public double? ThresholdPercent { get; init; }
        public long? InputCount { get; init; }
        public long? SuccessCount { get; init; }
        public long? SuccessRowCount { get; init; }
        public long? FailedRowCount { get; init; }
        public long? OverlapCount { get; init; }
        public long? UnaccountedCount { get; init; }
        public long? UnexpectedCount { get; init; }
        public long? PendingCount { get; init; }
        public int? IsBalanced { get; init; }
        public string? SampleIds { get; init; }
        public string? NotificationKey { get; init; }
        public string? Subject { get; init; }
        public string? Recipients { get; init; }
    }
}
