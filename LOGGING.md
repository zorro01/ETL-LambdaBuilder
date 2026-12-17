# ETL load monitoring and validation

## One central event table

Every new monitoring record is appended to `EtlMonitor` in the Builder database. Its
`EventType` distinguishes:

| Event type | Contents |
|---|---|
| `RunMetadata` | Vendor, source database/schema, vocabulary schema, batch size, and building ID. Connection strings and credentials are not recorded here. |
| `RunState` | ETL run started, completed, or failed. |
| `ChunkState` / `ChunkProgress` | Chunk state transitions and periodic pending-slice/last-modified snapshots. |
| `Log` | Info, warning, and error messages. |
| `Reconciliation` | Per-chunk/slice input, success, failure, and balance counts. |
| `DataQuality` | Intermediate check results, including configured regex rules. |
| `Notification` | Notification send/failure audit and shared de-duplication/rate-limit state. |

The table is append-only; query it by `BuildingId`, `ChunkId`, `EventType`, `Status`, and
`CreatedAt`. Desktop `etl2` creates/updates the SQLite schema from `builderddl.sql`. For a
shared SQL Server Builder database, run
[`builder_mssql_etllog.sql`](./sources/Presentation/org.ohdsi.cdm.presentation.etl2/builder_mssql_etllog.sql).
Lambda and Azure Functions can write to the same table by setting `EtlLogConnectionString`
to that database. The shared table must exist before those functions run.

Example queries:

```sql
-- Recent run and chunk activity for one building
SELECT EventType, ChunkId, Status, CreatedAt, Message
FROM EtlMonitor
WHERE BuildingId = 42
ORDER BY CreatedAt DESC;

-- Latest observed state for each chunk
WITH latest AS (
    SELECT BuildingId, ChunkId, Status, CreatedAt,
           ROW_NUMBER() OVER (PARTITION BY BuildingId, ChunkId ORDER BY CreatedAt DESC) AS row_num
    FROM EtlMonitor
    WHERE EventType = 'ChunkState' AND BuildingId = 42
)
SELECT BuildingId, ChunkId, Status, CreatedAt
FROM latest
WHERE row_num = 1
ORDER BY ChunkId;

-- Errors and failing data-quality checks
SELECT EventType, ChunkId, CheckId, Status, FailedCount, TotalCount, CreatedAt, Message
FROM EtlMonitor
WHERE BuildingId = 42
  AND ((EventType = 'Log' AND Level = 'Error')
       OR (EventType = 'DataQuality' AND Status = 'Fail'))
ORDER BY CreatedAt DESC;
```

Existing databases may retain the former `EtlLog`, `EtlReconciliation`, `EtlNotification`, and
`EtlDataQuality` tables and their historical rows. New writes and monitor queries use `EtlMonitor`.

## Configurable regex checks

The framework embeds `sources/Framework/org.ohdsi.cdm.framework/Common/DataQuality/regex-validation.json`
with an empty rules list so no source-specific assumptions are enabled by default. To enable rules,
create a JSON file and set `DqRegexRulesPath` to its path in each ETL worker environment:

```json
{
  "rules": [
    {
      "table": "PERSON",
      "field": "PERSON_SOURCE_VALUE",
      "pattern": "^[A-Z0-9._-]{1,100}$",
      "severity": "Warning",
      "thresholdPercent": 5
    }
  ]
}
```

`table` must be a supported CDM table loaded by `ChunkData`. `field` matches either the C# property
name or its underscore-separated CDM column name, case-insensitively. Each table/field pair has one
rule; combine allowed forms in a regex alternation. Null values are tested as an empty string.
Patterns use .NET regular-expression syntax and a 100 ms match timeout; a timeout counts as a
failed record. Invalid configuration, unsupported fields, and invalid patterns fail configuration
instead of silently disabling validation.

Each rule records `TotalCount`, `FailedCount`, `FailedPercent`, `ThresholdPercent`, `Severity`,
`Pattern`, and sample person IDs in `EtlMonitor`. `Error` rules become failing checks only when
their failed percentage exceeds the configured threshold; `Warning` rules report warnings without
failing the check. Existing `DqThresholds` and `DqDisabledChecks` overrides also apply to regex
check IDs of the form `TABLE.regex_FIELD`. Error-level failures participate in the existing
`DataQuality:failOnError` merge gate.
