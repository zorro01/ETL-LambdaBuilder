using System.Text;
using org.ohdsi.cdm.framework.desktop.DbLayer;
using org.ohdsi.cdm.framework.desktop.Enums;
using org.ohdsi.cdm.framework.desktop.Notifications;

namespace org.ohdsi.cdm.framework.desktop
{
    /// <summary>
    /// Single entry point for logging used across every presentation layer (desktop "etl2"
    /// orchestrator, AWS Lambda builder/merge functions, Azure Functions builder, validation/test
    /// runners, ...).
    ///
    /// Historically every component only wrote free-form text to <c>Console.WriteLine</c> (captured,
    /// at best, by whatever console/CloudWatch/Application Insights stream happens to be attached to
    /// that particular process/chunk/attempt) - there was no single place to query "every error for
    /// BuildingId=42" or "how many chunks failed today across all machines". A handful of call sites
    /// (<see cref="org.ohdsi.cdm.framework.desktop.Base.DatabaseChunkBuilder"/>,
    /// <see cref="org.ohdsi.cdm.framework.desktop.Base.RedshiftChunkBuilder"/>) even still contain
    /// commented-out calls to a <c>Logger.Write</c>/<c>Logger.WriteError</c> API that apparently used
    /// to exist, which is a strong signal this was already identified as a gap.
    ///
    /// This class restores that API and backs it with a real, central, queryable table (<c>EtlMonitor</c>,
    /// see DbEtlMonitor) while keeping the existing Console output untouched (so nothing that currently
    /// depends on stdout/CloudWatch/Application Insights regresses). Persisting to the central table
    /// is best-effort and opt-in:
    ///  - Desktop/etl2 gets it automatically, reusing the same connection string already used for the
    ///    "Chunk"/"BuildingSettings" orchestration tables (<see cref="Settings.Settings.Initialize"/>).
    ///  - Any other host (Lambda, Azure Functions, RunValidation, ...) can opt in by calling
    ///    <see cref="Configure"/> once at start-up with any reachable connection string.
    ///  - If no connection string is configured/reachable, logging silently falls back to
    ///    console-only behaviour - a logging failure must never break the ETL pipeline.
    /// </summary>
    public class Logger
    {
        private static string _connectionString;

        /// <summary>
        /// Opt-in central logging for hosts that don't rely on <see cref="Settings.Settings"/>
        /// (e.g. AWS Lambda / Azure Functions). Pass null/empty to disable persistence again.
        /// </summary>
        public static void Configure(string connectionString)
        {
            _connectionString = connectionString;
        }

        internal static string ConnectionString
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(_connectionString))
                    return _connectionString;

                try
                {
                    // Desktop/etl2 already has a central metadata database configured for chunk
                    // orchestration - reuse it automatically, no extra configuration needed.
                    return Settings.Settings.Current?.Building?.BuilderConnectionString;
                }
                catch
                {
                    return null;
                }
            }
        }

        /// <summary>
        /// Writes an Info/Warning/Debug message to the console (unchanged behaviour) and, best
        /// effort, to the central EtlMonitor table.
        /// </summary>
        public static void Write(LogMessageTypes type, string message, int? chunkId = null, int? buildingId = null,
            long? personId = null, string source = null)
        {
            Console.WriteLine(FormatConsoleLine(type, message, chunkId, source));
            Persist(type, message, chunkId, buildingId, personId, source, null);

            // Every Error-level event is an "issue" for the support team (de-duplicated and
            // rate-limited by the Notifier; a no-op when notifications are not configured).
            if (type == LogMessageTypes.Error)
                Notifier.NotifyIssue(message, message, ResolveBuildingId(buildingId), chunkId, source);
        }

        /// <summary>
        /// Kept for parity with the original (previously disabled) call signature:
        /// <c>Logger.Write(chunkId, LogMessageTypes.Info, message)</c>.
        /// </summary>
        public static void Write(int? chunkId, LogMessageTypes type, string message)
        {
            Write(type, message, chunkId);
        }

        /// <summary>
        /// Writes an exception to the console (unchanged behaviour, same format as
        /// <see cref="CreateExceptionString(Exception)"/>) and, best effort, to the central EtlMonitor table.
        /// </summary>
        public static void WriteError(Exception e, int? chunkId = null, int? buildingId = null, long? personId = null,
            string source = null)
        {
            var exceptionText = CreateExceptionString(e);
            Console.WriteLine(FormatConsoleLine(LogMessageTypes.Error, exceptionText, chunkId, source));
            Persist(LogMessageTypes.Error, e.Message, chunkId, buildingId, personId, source, exceptionText);

            Notifier.NotifyIssue(e.Message, exceptionText, ResolveBuildingId(buildingId), chunkId, source,
                e.GetType().FullName);
        }

        /// <summary>
        /// Kept for parity with the original (previously disabled) call signature:
        /// <c>Logger.WriteError(chunkId, e)</c>.
        /// </summary>
        public static void WriteError(int? chunkId, Exception e)
        {
            WriteError(e, chunkId);
        }

        /// <summary>Writes a structured load-state or run-metadata event to the central monitor.</summary>
        public static void WriteMonitorEvent(string eventType, string status, string message,
            int? chunkId = null, int? buildingId = null, string source = null)
        {
            Console.WriteLine(FormatConsoleLine(LogMessageTypes.Info, $"{eventType}={status} | {message}", chunkId, source));

            var connectionString = ConnectionString;
            if (string.IsNullOrWhiteSpace(connectionString))
                return;

            try
            {
                new DbEtlMonitor(connectionString).Write(new EtlMonitorEntry
                {
                    EventType = eventType,
                    BuildingId = ResolveBuildingId(buildingId),
                    ChunkId = chunkId,
                    Status = status,
                    Source = source,
                    Message = message
                });
            }
            catch (Exception e)
            {
                Console.WriteLine($"[EtlMonitor] could not persist {eventType}={status}: {e.Message}");
            }
        }

        private static int? ResolveBuildingId(int? buildingId)
        {
            if (buildingId.HasValue)
                return buildingId;

            try
            {
                return Settings.Settings.Current?.Building?.Id;
            }
            catch
            {
                return null;
            }
        }

        private static string FormatConsoleLine(LogMessageTypes type, string message, int? chunkId, string source)
        {
            var line = $"{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} | {type.ToString().ToUpperInvariant()}";

            if (chunkId.HasValue)
                line += $" | ChunkId={chunkId}";

            if (!string.IsNullOrEmpty(source))
                line += $" | {source}";

            return $"{line} | {message}";
        }

        private static void Persist(LogMessageTypes type, string message, int? chunkId, int? buildingId,
            long? personId, string source, string exception)
        {
            var connectionString = ConnectionString;
            if (string.IsNullOrWhiteSpace(connectionString))
                return;

            try
            {
                buildingId = ResolveBuildingId(buildingId);
                new DbLog(connectionString).Write(type, buildingId, chunkId, personId, source, message, exception);
            }
            catch (Exception e)
            {
                Console.WriteLine($"[EtlMonitor] could not persist log event: {e.Message}");
            }
        }

        public static string CreateExceptionString(Exception e)
        {
            var sb = new StringBuilder();
            CreateExceptionString(sb, e, string.Empty);

            return sb.ToString();
        }

        private static void CreateExceptionString(StringBuilder sb, Exception e, string indent)
        {
            if (indent == null)
            {
                indent = string.Empty;
            }
            else if (indent.Length > 0)
            {
                sb.AppendFormat("{0}Inner ", indent);
            }

            sb.AppendFormat("Exception Found:\n{0}Type: {1}", indent, e.GetType().FullName);
            sb.AppendFormat("\n{0}Message: {1}", indent, e.Message);
            sb.AppendFormat("\n{0}Source: {1}", indent, e.Source);
            sb.AppendFormat("\n{0}Stacktrace: {1}", indent, e.StackTrace);

            if (e.InnerException != null)
            {
                sb.Append('\n');
                CreateExceptionString(sb, e.InnerException, indent + "  ");
            }
        }
    }
}