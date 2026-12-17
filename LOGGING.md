# Logging assessment & central `EtlLog` table

## TL;DR

Yes - the codebase clearly benefits from (and was originally designed for) a single, central,
queryable log table. This change introduces one (`EtlLog`) and a small shared `Logger` API to
write to it, and wires it into the most important failure paths of every builder
(desktop `etl2`, AWS Lambda, Azure Functions). Nothing that currently depends on console/
CloudWatch/Application Insights output is removed - the central table is an **addition**, not a
replacement, and writing to it is always best-effort (a logging failure can never break the ETL).

## What was there before

* Logging was **317 `Console.WriteLine` calls spread across 37 files**, one independent
  `CreateExceptionString` implementation duplicated **3 times**
  (`org.ohdsi.cdm.framework.desktop.Logger`, `org.ohdsi.cdm.presentation.lambdabuilder.Function`,
  `org.ohdsi.cdm.presentation.azurebuilder.FunctionCdmEtl`), and no shared abstraction.
* Where an exception was caught, the only thing that happened to it was:
  * AWS Lambda: `Console.WriteLine(...)` -> CloudWatch (per-invocation log group, plain text,
    not queryable across chunks/buildings without scripting CloudWatch Insights queries).
  * Azure Functions: mostly `_logger.LogInformation("error: ...")` (note: *Information*, not
    *Error* - so these exceptions don't even surface correctly in Application Insights'
    severity-based alerting) -> Application Insights.
  * Desktop `etl2`: plain `Console.WriteLine` to whatever terminal/redirected file happens to be
    attached to that machine - nothing is persisted anywhere.
* The orchestration database already used by `etl2` (`BuilderConnectionString`, the `Chunk`/
  `BuildingSettings` tables) has a `Chunk.Failed` **timestamp** column, but it is only ever
  written in one unused method (`DbChunk.ChunkFailed` - dead code) and never stores *why* a chunk
  failed, only *that* something, at some point, set it.
* Strong evidence this was already recognised as a gap: `DatabaseChunkBuilder.cs` and
  `RedshiftChunkBuilder.cs` contain **commented-out calls** to a `Logger.Write(chunkId,
  LogMessageTypes.Info, message)` / `Logger.WriteError(chunkId, exception)` API that doesn't
  exist anywhere in the current code - i.e. a central logging facility used to be planned/built
  and was disabled at some point, with the console-only fallback left behind instead.

## What this change adds

### 1. A central `EtlLog` table

```
EtlLog(BuildingId, ChunkId, PersonId, Level, Source, Message, Exception, MachineName, CreatedAt)
```

* Created automatically for the default desktop setup (`builderddl.sql`, the same SQLite
  `builder.db` that already stores `Chunk`/`BuildingSettings`) - including an idempotent
  upgrade path for already-existing `builder.db` files (`Program.cs`).
* `sources/Presentation/org.ohdsi.cdm.presentation.etl2/builder_mssql_etllog.sql` is provided for
  teams that point the `Builder` connection string at a shared SQL Server instead of a local
  SQLite file (multiple build machines writing to the same place).

### 2. One shared `Logger` API (`org.ohdsi.cdm.framework.desktop.Logger`)

```csharp
Logger.Write(chunkId, LogMessageTypes.Info, "message");     // Info/Warning/Debug
Logger.WriteError(chunkId, exception);                      // Error, full stack trace
```

(plus richer overloads that also accept `buildingId`, `personId`, `source` for finer-grained
querying later). Every call still prints to the console exactly as before (so CloudWatch/
Application Insights/terminal output is unaffected) **and**, best-effort, inserts one row into
`EtlLog`:

* Desktop/`etl2` gets this for free - it already has `BuilderConnectionString` configured.
* Any other host opts in with one line: `Logger.Configure(connectionString)`. AWS Lambda and
  Azure Functions now call this at start-up with an optional `EtlLogConnectionString` environment
  variable; if it isn't set, behaviour is 100% unchanged (console/CloudWatch/App Insights only).
* If the table doesn't exist yet, or the database is unreachable, the write is swallowed - a
  logging problem must never take down the ETL.

### 3. Wired into the real failure paths

* `DatabaseChunkBuilder`, `RedshiftChunkBuilder` (the two files with the dead `//Logger...`
  comments) - restored for real, backed by the new table.
* AWS Lambda `Function`, `LambdaChunkBuilder`, `LambdaChunkPart`, `Saver`, `Vocabulary` - the
  per-chunk retry loop and the main `FunctionHandler`/`FunctionHandler2` catch blocks now record
  every retry/failure centrally (with `BuildingId`/`ChunkId`), in addition to CloudWatch. The
  duplicated `CreateExceptionString` was removed in favour of the shared implementation.
* Azure `FunctionCdmEtl`, `Saver` - same treatment; also fixed the main exception handler to log
  at `Error` severity instead of `Information` in Application Insights, and removed the third
  duplicate of `CreateExceptionString`.
* Desktop `etl2`: `ETL.cs`, `ChunkManager.cs`, `ChunkStateController.cs`,
  `DatabricksETLController.cs`, `Program.cs` main catch.

### 4. Querying it

Because every host can write into the same table, one query answers things that used to require
grepping several CloudWatch log groups/Application Insights/terminal scrollback by hand, e.g.:

```sql
SELECT CreatedAt, ChunkId, Source, Message
FROM EtlLog
WHERE BuildingId = 42 AND Level = 'Error'
ORDER BY CreatedAt DESC;
```

`DbLog.GetErrors(buildingId)` exposes the same thing from C# for building monitoring/alerting on
top of it later (e.g. "email me if any BuildingId has more than N errors in the last hour").

## Record balance (reconciliation) checks

Every load is now checked for primary-key balance (the primary key is `PERSON_ID`):

```
input PK count  ==  success PK count (written to PERSON)  +  failed PK count (written to METADATA_TMP with an attrition reason)
```

"Discarded drug count" rows in METADATA_TMP are informational (the person is still loaded), so
they never count as failed. The equation on its own can hide errors that cancel out (one person
missing plus another written twice still adds up), so a result is only **balanced** when all of
these hold:

| Check | Meaning when non-zero |
|---|---|
| `Difference = Input - (Success + Failed)` | the equation itself doesn't hold |
| `OverlapCount` | a key is both in PERSON and rejected in METADATA_TMP |
| `UnaccountedCount` | an input key is in neither output (silently dropped) |
| `UnexpectedCount` | an output key that is not in the input (post-load only) |
| `SuccessRowCount != SuccessCount` / `FailedRowCount != FailedCount` | a key was written more than once |

### Two stages

1. **`Load` (in-process, inside every builder)**: `LambdaChunkPart`, `AzureChunkPart` and
   `DatabaseChunkPart` record each person handed to `PersonBuilder.Build` together with its
   outcome (`ReconciliationLedger`). An outcome only counts once it has actually been written:
   for Lambda/Azure that's when the restore point moves past the person, so a timed-out
   invocation doesn't report persons it will redo on the next attempt (those are reported as
   `PendingCount`). One result per chunk / slice / attempt.
   * The desktop `DatabaseChunkPart.Save()` skips writing completely when a chunk has no
     successful persons, so the rejected persons' METADATA_TMP rows are lost too. Those persons
     are now reported as *unaccounted* instead of disappearing silently.
2. **`PostLoad` (after the load, from what was persisted)**: `Validation` compares the `_chunks`
   input file for each chunk with the PERSON and METADATA_TMP output (S3). An unbalanced chunk is
   now **invalid** (`ChunkValidationResult.IsValid` includes `Reconciliation.IsBalanced`). Before,
   output keys that weren't in the input never made a chunk invalid.
   * `etl2`: the per-chunk monitor (`ChunkStateController`) marks unbalanced chunks `Invalid`.
     The validation step prints the building-wide totals, and by default **stops before the merge
     step** when the load isn't balanced (`AppSettings:failOnUnbalancedLoad`, default `true`).
   * `RunValidation` prints `Input = Success + Failed (diff)` for every chunk.

### Where results go

Every check is written through `ReconciliationReporter`:
* to the console/CloudWatch/EtlLog via `Logger`: `Info` when balanced, `Error` when not, with up
  to 20 sample unaccounted PersonIds;
* as one row in the central **`EtlReconciliation`** table (same database as `EtlLog`; created by
  `builderddl.sql`, the `builder.db` upgrade path in `Program.cs`, or
  `builder_mssql_etllog.sql` for SQL Server). Lambda/Azure only write rows here when
  `EtlLogConnectionString` is set.

```sql
-- every unbalanced check for a building
SELECT Stage, ChunkId, SliceId, Attempt, InputCount, SuccessCount, FailedCount,
       InputCount - SuccessCount - FailedCount AS Difference,
       OverlapCount, UnaccountedCount, UnexpectedCount, SampleUnaccountedIds, CreatedAt
FROM EtlReconciliation
WHERE BuildingId = 42 AND IsBalanced = 0
ORDER BY CreatedAt DESC;
```

### Fixes made along the way (required for the post-load check to run at all)

* `etl2/Program.cs` validation step called a `Validation` constructor and a `ValidateBuildingId`
  overload that don't exist (the project could not compile with validation enabled). It now uses
  the current API (`GetS3InfoForValidation()` + `ValidateBuildingId()`).
* `ChunkStateController.Validate()` never called `GetS3InfoForValidation()`, so validation always
  threw and every chunk ended in `Error` state instead of `Valid`/`Invalid`.

## Support-team notifications (email)

When an issue happens, the support team (e.g. `Support_team@Test.com`) gets an email. "Issue"
means **any Error-level event** logged through `Logger`, so no call site has to know about email:

* any exception in the builders, savers, vocabulary load, monitor or `etl2` itself (including a
  fatal crash of `etl2` - the email is sent before the process exits);
* an unbalanced reconciliation (`input != success + failed`, overlaps, unaccounted/unexpected keys);
* post-load validation failure (`etl2` stops before the merge step);
* cases that used to end **silently** and are now reported as errors:
  * Lambda `FunctionHandler2` giving up after 55 attempts ("Too many attempts" was console only);
  * Lambda `FunctionHandler` giving up after 15 attempts (returned `null` with no log at all);
  * a chunk timing out in the `etl2` monitor (console only before);
  * a chunk failing post-load validation for reasons other than balance (missing files, duplicates...);
  * an end-of-run summary listing every Invalid / Timeout / Error chunk.

Warnings (e.g. a load/save retry that later succeeds) never send email.

### Avoiding alert storms

One root cause usually produces many errors: the exception goes up through several catch blocks,
retries run up to 55 times, and hundreds of Lambdas fail the same way. So:

* **De-duplication**: the same issue (building + exception type + message with numbers ignored,
  so `ChunkId=5` and `ChunkId=6` count as the same issue) is emailed at most once per
  `dedupWindowMinutes` (default 60; 0 disables).
* **Hourly cap**: at most `maxPerHour` emails per rolling hour (default 20).
* Both are enforced in-process, and **across processes** (parallel Lambdas, several machines)
  through the central `EtlNotification` table when the central DB is configured
  (`EtlLogConnectionString` for Lambda/Azure; automatic for `etl2`).
* Suppressed notifications are counted and mentioned in the next email; every occurrence is still
  in `EtlLog`.
* Each email includes the building/chunk, machine, source, the error and stack trace, and the SQL
  to run against `EtlLog` / `EtlReconciliation`.
* **Secrets are masked** before sending (passwords/PWD, AWS secret keys and access key ids, Azure
  account keys, SAS `sig`, tokens). This matters because some existing messages include
  connection strings and keys.
* A failure to send is printed to the console and recorded in `EtlNotification` (`Status=Failed`).
  It never breaks the ETL, and the next occurrence retries.

### Configuration

Notifications are **off** until recipients, an SMTP host and a From address are all set. Any SMTP
relay works (AWS SES SMTP interface, Office 365, internal relay). Use port 587 or 25 with
STARTTLS; implicit-TLS port 465 is not supported by .NET's `SmtpClient`.

`etl2` - `appsettings.json`:

```json
"Notification": {
  "recipients": [ "Support_team@Test.com", "another.person@Test.com" ],
  "from": "cdm-etl@Test.com",
  "smtpHost": "email-smtp.us-east-1.amazonaws.com",
  "smtpPort": "587",
  "smtpUser": "...",
  "smtpPassword": "",
  "smtpEnableSsl": "true",
  "dedupWindowMinutes": "60",
  "maxPerHour": "20",
  "environment": "PROD"
}
```

Any value left empty falls back to the matching environment variable below. Keep the SMTP
password in `NotifySmtpPassword` rather than in the file.

AWS Lambda / Azure Functions - environment variables (app settings):

| Variable | Example |
|---|---|
| `NotifyRecipients` | `Support_team@Test.com;another.person@Test.com` |
| `NotifyFrom` | `cdm-etl@Test.com` |
| `NotifySmtpHost` / `NotifySmtpPort` | `email-smtp.us-east-1.amazonaws.com` / `587` |
| `NotifySmtpUser` / `NotifySmtpPassword` | SMTP credentials |
| `NotifySmtpEnableSsl`, `NotifySmtpTimeoutSeconds` | `true`, `15` |
| `NotifyDedupMinutes`, `NotifyMaxPerHour` | `60`, `20` |
| `NotifyEnvironment` | `PROD` (shown in the subject) |
| `EtlLogConnectionString` | optional; enables cross-Lambda de-duplication and the audit table |

A Lambda running inside a VPC needs outbound access (NAT or a VPC endpoint) to reach the SMTP host.

Other channels (Teams/Slack webhook, SNS) can be added by implementing `INotificationChannel`
and passing it to `Notifier.Configure(settings, channel)`.

```sql
-- what was sent to the support team, and what failed to send
SELECT SentAt, Status, BuildingId, ChunkId, Subject, Recipients, Error
FROM EtlNotification ORDER BY SentAt DESC;
```

> **Note:** `sources/Presentation/org.ohdsi.cdm.presentation.etl2/appsettings.json` is git-ignored
> (each environment keeps its own). The `Notification`, `DataQuality` and `AppSettings:failOnUnbalancedLoad`
> snippets in this document are the reference to copy into each environment's file. Without them
> the defaults apply: notifications off, data quality checks on, and the merge step blocked on an
> unbalanced load or a failed Error-severity check.

## Intermediate data quality checks

Until now data quality was only checked **after** the whole CDM was loaded (DataQualityDashboard,
see `dqd_thresholds/`). Problems introduced by the transformation were only found once the full
build had finished. The builders now check every batch of **transformed records right before it
is written** (stage `PreLoad`), in all three builders (AWS Lambda `LambdaChunkPart`, Azure
`AzureChunkPart`, desktop `DatabaseChunkPart`). The checks only count; they never change or drop
records.

Why this matters here: `DataRecordExtensions.GetDateTime` silently turns a missing or unparseable
source date into `DateTime.MinValue`. Nothing flagged this before, so a wrong date column or
format could flow all the way into the CDM. `invalid_start_date` now catches it per chunk.

### Checks (default severity / threshold = max % of failing records tolerated)

| Table | Check | Severity | Threshold |
|---|---|---|---|
| PERSON | `duplicate_person_id` | Error | 0% |
| PERSON | `invalid_year_of_birth` (missing, before 1850, future) | Error | 0% |
| PERSON | `gender_concept_missing` (null or 0) | Warning | 1% |
| PERSON | `no_observation_period` | Error | 0% |
| OBSERVATION_PERIOD | `orphan_person`, `invalid_start_date`, `end_before_start` | Error | 0% |
| OBSERVATION_PERIOD | `overlapping_periods` | Warning | 0% |
| DEATH | `orphan_person`, `invalid_start_date`, `multiple_deaths_per_person` | Error | 0% |
| DEATH | `before_birth`, `start_in_future` | Warning | 0% |
| PAYER_PLAN_PERIOD | `orphan_person`, `invalid_start_date`, `end_before_start` | Error | 0% |
| VISIT_OCCURRENCE, VISIT_DETAIL, CONDITION_OCCURRENCE, DRUG_EXPOSURE, PROCEDURE_OCCURRENCE, DEVICE_EXPOSURE, MEASUREMENT, OBSERVATION | `orphan_person`, `invalid_start_date`, `end_before_start` | Error | 0% |
| (same tables, except VISIT_OCCURRENCE) | `visit_not_found` (VISIT_OCCURRENCE_ID not in VISIT_OCCURRENCE for the person) | Error | 0% |
| (same tables) | `start_in_future` | Warning | 0% |
| (same tables) | `before_birth` | Warning | 1% |
| (same tables) | `outside_observation_period` | Warning | 5% |
| (same tables) | `concept_id_zero` (unmapped) | Warning | 25% |
| DRUG_EXPOSURE | `negative_quantity`, `negative_days_supply` | Warning | 0% |
| MEASUREMENT | `range_low_above_high` | Warning | 0% |

A check **fails** when `failed % > threshold`. Results add up over all batches a chunk/slice
writes, and are reported once per chunk/slice/attempt. The `Era` vendor (which only recomputes
eras and emits placeholder persons) is skipped.

### What happens on failure

* Failed **Error**-severity check → `Error` in `EtlLog` → **support-team email** (de-duplicated
  per check per building, so 500 slices failing the same check send one email).
* Failed **Warning**-severity check → `Warning` in `EtlLog`, no email.
* Every check that found at least one bad record gets a row in the central **`EtlDataQuality`**
  table with counts, %, threshold, status and sample PersonIds.
* `etl2` **stops before the merge step** if any Error check failed for the building
  (`DataQuality:failOnError`, default `true`). The gate reads `EtlDataQuality`, so Lambda/Azure
  results are only included when they write to the same central database
  (`EtlLogConnectionString` pointing at the SQL Server the `etl2` `Builder` connection uses).

### Tuning

Thresholds can be overridden per check (`TABLE.name`) or per rule for every table (`name`).
Checks can be disabled the same way.

`etl2` `appsettings.json`:

```json
"DataQuality": {
  "enabled": "true",
  "failOnError": "true",
  "thresholds": { "CONDITION_OCCURRENCE.concept_id_zero": "40", "outside_observation_period": "10" },
  "disabledChecks": [ "PERSON.gender_concept_missing" ]
}
```

AWS Lambda / Azure Functions (environment variables; they also override `etl2` settings):

| Variable | Example |
|---|---|
| `DqEnabled` | `true` |
| `DqThresholds` | `CONDITION_OCCURRENCE.concept_id_zero=40;outside_observation_period=10` |
| `DqDisabledChecks` | `PERSON.gender_concept_missing;DEATH.before_birth` |

```sql
-- which checks failed for a building, and how badly
SELECT CheckId, Status, SUM(FailedCount) AS Failed, SUM(TotalCount) AS Total, COUNT(*) AS Batches
FROM EtlDataQuality WHERE BuildingId = 42
GROUP BY CheckId, Status ORDER BY Status, Failed DESC;
```

## Suggested follow-ups (not done here, to keep this change reviewable)

* Migrate the remaining ~280 purely informational `Console.WriteLine` calls the same way, at
  `LogMessageTypes.Debug/Info` level, if/when per-chunk progress needs to be queryable too (not
  just failures).
* Consider a retention/partitioning policy for `EtlLog` once it is adopted broadly (it's an
  append-only table; a build processing millions of persons across thousands of chunks will
  generate a correspondingly large number of rows if every info-level message is migrated too).
* `RunLocal`/`RunETL` (developer test harnesses) were intentionally left untouched.
* The post-load reconciliation reads S3 only (like the existing `Validation`); Azure Blob output
  only gets the in-process `Load` check for now.
* Intermediate checks flag problems but don't quarantine records. Moving failing records to a
  reject table instead of loading them would be a behaviour change to agree on first.
* A source-stage check (raw rows read vs rows turned into records, per source file) would catch
  rows dropped by the query definitions' conditions. It needs counters in every `*Definition`
  class.
* The post-load check is per chunk over the person key. Row-level balance for event tables
  (e.g. source claim rows -> condition/drug/... rows) would need per-table input/output counters
  in the person builders, which is a larger change.
