using Amazon.S3;
using Amazon.S3.Transfer;
using CommandLine;
using Microsoft.Extensions.Configuration;
using org.ohdsi.cdm.framework.common.Enums;
using org.ohdsi.cdm.framework.common.Utility;
using org.ohdsi.cdm.framework.Common.Utility.Validation;
using org.ohdsi.cdm.framework.desktop.DbLayer;
using org.ohdsi.cdm.framework.desktop.Helpers;
using org.ohdsi.cdm.framework.desktop.Settings;
using System;
using System.Collections.Generic;
using System.Data.Odbc;
using System.Data.SQLite;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace org.ohdsi.cdm.presentation.etl
{

    class Program
    {
        static int Main(string[] arguments)
        {
            bool skipETL = true;
            bool skipValidation = true;

            bool skipMerge = true;
            var skipLookupCreation = true;
            var skipBuild = true;
            var skipVocabularyCopying = true;
            var skipChunkCreation = true;
            var resumeChunkCreation = true;

            var versionId = 0;

            var sourceCluster = string.Empty;
            var sourceDb = string.Empty;
            var sourceSchema = string.Empty;

            var vocabularySchema = string.Empty;
            Vendor vendor = null;
            string vendorName = null;
            int batchSize = 0;

            bool createNewBuildingId = true;

            bool skipCdmsource = true;
            string chunkSchema = null;

            int functionChunkSize = 0;
            int maxFunctions = 0;

            var r = Parser.Default.ParseArguments<Options>(arguments)
                  .WithParsed<Options>(o =>
                  {
                      skipETL = o.SkipETL.Value;
                      skipLookupCreation = o.SkipLookup.Value;
                      skipBuild = o.SkipBuild.Value;
                      skipChunkCreation = o.SkipChunk.Value;
                      skipValidation = o.SkipValidation.Value;
                      skipVocabularyCopying = o.SkipVocabulary.Value;
                      skipMerge = o.SkipMerge.Value;
                      versionId = o.VersionId;
                      sourceCluster = o.SourceCluster;
                      sourceSchema = o.SourceSchema;
                      sourceDb = o.SourceDb;
                      vocabularySchema = o.VocabularySchema;
                      vendorName = o.Vendor;
                      batchSize = o.BatchSize;
                      createNewBuildingId = o.CreateNewBuildingId.Value;
                      skipCdmsource = o.CdmSource.Value;
                      resumeChunkCreation = o.ResumeChunk.Value;
                      chunkSchema = o.ChunkSchema;
                      functionChunkSize = o.FunctionChunkSize;
                      maxFunctions = o.MaxFunctions;
                  });

            if (r.Tag.ToString() != "Parsed")
                return -1;

            try
            {
                Console.WriteLine("CurrentDirectory: " + Path.GetDirectoryName(Assembly.GetEntryAssembly().Location));

                var builder = new ConfigurationBuilder()
                    .AddJsonFile("appsettings.json");

                IConfigurationRoot configuration = builder.Build();

                // Support-team notifications for every Error-level issue (see Notifier). Configured
                // first so that even start-up failures reach the support team.
                framework.desktop.Notifications.Notifier.Configure(ReadNotificationSettings(configuration));

                // Intermediate data quality checks (run inside every builder before records are written).
                var failOnDataQualityError = ConfigureDataQuality(configuration);

                vendor = EtlLibrary.CreateVendorInstance(configuration.GetSection("AppSettings")["etlLibraryPath"], vendorName);

                var builderConnectionString = configuration.GetConnectionString("Builder");

                if (!File.Exists(builderConnectionString.Replace("Data Source=", "")))
                {
                    using var connection = new SQLiteConnection(builderConnectionString);
                    connection.Open();

                    var command = connection.CreateCommand();
                    command.CommandText = File.ReadAllText("builderddl.sql");
                    command.ExecuteNonQuery();
                }
                else
                {
                    // Upgrade path for builder.db files created before the central EtlLog /
                    // EtlReconciliation / EtlNotification / EtlDataQuality tables were introduced - idempotent, always safe to re-run.
                    using var connection = new SQLiteConnection(builderConnectionString);
                    connection.Open();

                    var command = connection.CreateCommand();
                    command.CommandText = "CREATE TABLE IF NOT EXISTS [EtlLog]([BuildingId] [int] NULL, [ChunkId] [int] NULL, " +
                        "[PersonId] [bigint] NULL, [Level] [nvarchar](10) NOT NULL, [Source] [nvarchar](200) NULL, " +
                        "[Message] [nvarchar](4000) NULL, [Exception] [nvarchar](4000) NULL, [MachineName] [nvarchar](100) NULL, " +
                        "[CreatedAt] [datetime] NOT NULL);" +
                        "CREATE TABLE IF NOT EXISTS [EtlReconciliation]([BuildingId] [int] NULL, [ChunkId] [int] NULL, " +
                        "[SliceId] [nvarchar](50) NULL, [Attempt] [int] NULL, [Stage] [nvarchar](20) NOT NULL, " +
                        "[InputCount] [bigint] NOT NULL, [SuccessCount] [bigint] NOT NULL, [FailedCount] [bigint] NOT NULL, " +
                        "[SuccessRowCount] [bigint] NOT NULL, [FailedRowCount] [bigint] NOT NULL, [OverlapCount] [bigint] NOT NULL, " +
                        "[UnaccountedCount] [bigint] NOT NULL, [UnexpectedCount] [bigint] NOT NULL, [PendingCount] [bigint] NOT NULL, " +
                        "[IsBalanced] [int] NOT NULL, [SampleUnaccountedIds] [nvarchar](4000) NULL, [MachineName] [nvarchar](100) NULL, " +
                        "[CreatedAt] [datetime] NOT NULL);" +
                        "CREATE TABLE IF NOT EXISTS [EtlNotification]([NotificationKey] [nvarchar](64) NOT NULL, [BuildingId] [int] NULL, " +
                        "[ChunkId] [int] NULL, [Subject] [nvarchar](400) NULL, [Recipients] [nvarchar](1000) NULL, " +
                        "[Status] [nvarchar](20) NOT NULL, [Error] [nvarchar](4000) NULL, [MachineName] [nvarchar](100) NULL, " +
                        "[SentAt] [datetime] NOT NULL);" +
                        "CREATE TABLE IF NOT EXISTS [EtlDataQuality]([BuildingId] [int] NULL, [ChunkId] [int] NULL, " +
                        "[SliceId] [nvarchar](50) NULL, [Attempt] [int] NULL, [Stage] [nvarchar](20) NOT NULL, " +
                        "[CheckId] [nvarchar](100) NOT NULL, [TableName] [nvarchar](50) NOT NULL, [CheckName] [nvarchar](50) NOT NULL, " +
                        "[Severity] [nvarchar](10) NOT NULL, [TotalCount] [bigint] NOT NULL, [FailedCount] [bigint] NOT NULL, " +
                        "[FailedPercent] [float] NOT NULL, [ThresholdPercent] [float] NOT NULL, [Status] [nvarchar](10) NOT NULL, " +
                        "[SamplePersonIds] [nvarchar](1000) NULL, [MachineName] [nvarchar](100) NULL, [CreatedAt] [datetime] NOT NULL);";
                    command.ExecuteNonQuery();
                }

                Console.WriteLine("builder: local file (builder.db)");

                Settings.Initialize(builderConnectionString, Environment.MachineName);

                // Every Logger.Write/Logger.WriteError call from now on (this process, any chunk
                // builder, the Lambda/Azure functions it triggers if they set EtlLogConnectionString
                // to the same value) is persisted into the central "EtlLog" table of builder.db, in
                // addition to the console - see org.ohdsi.cdm.framework.desktop.Logger.
                Console.WriteLine($"Central EtlLog table: {builderConnectionString}");

                Settings.Current.CloudStorageUri = configuration.GetSection("AppSettings")["cloudStorageUri"];
                Settings.Current.CloudStorageHolder = configuration.GetSection("AppSettings")["cloudStorageHolder"];
                Settings.Current.CloudPrefix = configuration.GetSection("AppSettings")["cloudPrefix"];
                Settings.Current.CloudStorageConnectionString = configuration.GetSection("AppSettings")["cloudStorageConnectionString"];

                Settings.Current.CloudTriggerStorageUri = configuration.GetSection("AppSettings")["cloudTriggerStorageUri"];
                Settings.Current.CloudTriggerStorageHolder = configuration.GetSection("AppSettings")["cloudTriggerStorageHolder"];
                Settings.Current.CloudTriggerPrefix = configuration.GetSection("AppSettings")["cloudTriggerPrefix"];
                Settings.Current.CloudTriggerStorageConnectionString = configuration.GetSection("AppSettings")["cloudTriggerStorageConnectionString"];

                Settings.Current.CloudStorageKey = configuration.GetSection("AppSettings")["cloudStorageKey"];
                Settings.Current.CloudStorageSecret = configuration.GetSection("AppSettings")["cloudStorageSecret"];
                Settings.Current.CloudStorageName = configuration.GetSection("AppSettings")["cloudStorageName"];

                Settings.Current.CloudTriggerStorageKey = configuration.GetSection("AppSettings")["cloudTriggerStorageKey"];
                Settings.Current.CloudTriggerStorageSecret = configuration.GetSection("AppSettings")["cloudTriggerStorageSecret"];
                Settings.Current.CloudTriggerStorageName = configuration.GetSection("AppSettings")["cloudTriggerStorageName"];


                Settings.Current.CDMFolder = configuration.GetSection("AppSettings")["cdmFolder"];
                Settings.Current.Folder = Path.GetDirectoryName(Assembly.GetEntryAssembly().Location);

                Settings.Current.ParallelQueries = int.Parse(configuration.GetSection("AppSettings")["parallelQueries"]);
                Settings.Current.ParallelChunks = int.Parse(configuration.GetSection("AppSettings")["parallelChunks"]);

                Settings.Current.UseS3forDatabricks = bool.Parse(configuration.GetSection("AppSettings")["useS3forDatabricks"]);

                Console.WriteLine($"ParallelQueries {Settings.Current.ParallelQueries}; ParallelChunks {Settings.Current.ParallelChunks}");

                Settings.Current.MaxFunctions = maxFunctions;

                Console.WriteLine($"MaxFunctions: {Settings.Current.MaxFunctions}");

                Console.WriteLine();
                Console.WriteLine("initializing building settings...");

                var vocabularyConnectionString = configuration.GetConnectionString("Vocabulary");

                var sourceConnectionString = string.Empty;
                if (string.IsNullOrWhiteSpace(sourceCluster))
                {
                    sourceConnectionString = configuration.GetConnectionString("Source");
                }
                else
                {
                    sourceConnectionString = sourceCluster;
                }

                sourceConnectionString = sourceConnectionString.Replace("{db}", sourceDb).Replace("{sc}", sourceSchema);

                vocabularyConnectionString = vocabularyConnectionString.Replace("{db}", vocabularySchema);
                var destinationConnectionString = "Driver={Amazon Redshift (x64)};Server=fake;Database={db};Sc=cdm;UID=user1;PWD=pswd;Port=5439;SSL=true;Sslmode=Require";
                destinationConnectionString =
                    destinationConnectionString.Replace("{db}", "cdm_" + vendor + DateTime.Now.ToString("d_MMM_HHmmss"));


                if (vendor == null)
                    throw new Exception("Error: Vendor.None");

                if (batchSize <= 0)
                    throw new Exception("Error: batchSize <= 0");

                Settings.Current.Building.BatchSize = batchSize;
                Settings.Current.Building.RawSourceConnectionString = sourceConnectionString;
                Settings.Current.Building.RawVocabularyConnectionString = vocabularyConnectionString;
                Settings.Current.Building.RawDestinationConnectionString = destinationConnectionString;
                Settings.Current.Building.Vendor = vendor;
                Settings.Current.Building.EtlLibraryPath = configuration.GetSection("AppSettings")["etlLibraryPath"];
                

                if (!createNewBuildingId)
                {
                    var dbBuildingSettings = new DbBuildingSettings(configuration.GetConnectionString("Builder"));
                    var buildingId = dbBuildingSettings.GetBuildingId(sourceConnectionString, vocabularyConnectionString, vendor);

                    if (buildingId.HasValue)
                    {
                        Settings.Current.Building.Load(buildingId.Value);
                    }
                    else
                    {
                        Console.WriteLine("buildingId not found");
                    }
                }

                var sourceOdbc = new OdbcConnectionStringBuilder(sourceConnectionString);
                var vocabOdbc = new OdbcConnectionStringBuilder(vocabularyConnectionString);

                Settings.Current.Building.Save();
                if(sourceOdbc.ContainsKey("server"))
                    Console.WriteLine($"source:{sourceOdbc["server"]}; {sourceDb}; {sourceSchema}");

                if (sourceOdbc.ContainsKey("host"))
                    Console.WriteLine($"host:{sourceOdbc["host"]}; {sourceDb}; {sourceSchema}");

                if (vocabOdbc.ContainsKey("server"))
                    Console.WriteLine($"vocabulary:{vocabOdbc["server"]}; {vocabularySchema}");

                if (vocabOdbc.ContainsKey("host"))
                    Console.WriteLine($"vocabulary:{vocabOdbc["host"]}; {vocabularySchema}");

                Console.WriteLine($"vendor:{vendor}");
                Console.WriteLine($"Cdm:{Settings.Current.Building.Cdm}");
                Console.WriteLine($"BatchSize:{Settings.Current.Building.BatchSize}");
                Console.WriteLine($"BuildingId:{Settings.Current.Building.Id}");
                Console.WriteLine("building settings - initialized successfully");

                if (skipCdmsource)
                {
                    Console.WriteLine("Update CDM_SOURCE table step was skipped");
                }
                else
                {
                    var dbSource = new DbSource(sourceConnectionString, null, sourceSchema);
                    var sourceReleaseDate = dbSource.GetSourceReleaseDate();
                    var sourceVersionId = dbSource.GetSourceVersionId();
                    var vocabularyVersion = DbBuildingSettings.GetVocabularyVersion(vocabularyConnectionString, vocabularySchema);

                    Console.WriteLine("SourceReleaseDate:" + sourceReleaseDate);
                    Console.WriteLine("VocabularyVersion:" + vocabularyVersion);

                    ETL.SaveCdmSource(DateTime.Parse(sourceReleaseDate), vocabularyVersion);
                    ETL.SaveMetadata(sourceVersionId, versionId.ToString());
                    ETL.SaveVersion(versionId);

                    Console.WriteLine($"****************************************************************");
                }

                if (skipETL)
                {
                    Console.WriteLine("ETL step was skipped");
                }
                else
                {
                    if (skipChunkCreation)
                    {
                        Console.WriteLine("Chunk creation skipped");
                    }
                    else
                    {
                        if (!resumeChunkCreation)
                        {
                            //TMP
                            ETL.SaveEtlLookupsToCloudStorage();
                            ETL.CreateChunks(chunkSchema, functionChunkSize);
                        }
                        else
                        {
                            Console.WriteLine("Chunk creation resumed");
                        }

                        ETL.MoveRawDataCloudStorage(chunkSchema, sourceSchema);
                    }

                    if (skipVocabularyCopying)
                    {
                        Console.WriteLine("Vocabulary tables copying skipped");
                    }
                    else
                    {
                        ETL.CopyVocabularyTables();
                    }

                    if (skipLookupCreation)
                    {
                        Console.WriteLine("Lookup tables creation skipped");
                    }
                    else
                    {
                        ETL.CreateSystemDataTables();
                    }

                    /*
                    if (skipBuild)
                    {
                        ETL.Build();
                    }
                    else
                    {
                        Console.WriteLine("Build step was skipped");
                    }*/
                }

                if (skipValidation)
                {
                    Console.WriteLine("Validation step was skipped");
                }
                else
                {
                    var validation = new Validation(Settings.Current.CloudStorageKey,
                        Settings.Current.CloudStorageSecret,
                        Settings.Current.CloudStorageName,
                        Settings.Current.CDMFolder,
                        Settings.Current.Building.Vendor,
                        Settings.Current.Building.Id.Value);

                    validation.GetS3InfoForValidation();
                    var result = validation.ValidateBuildingId();

                    // Post-load primary-key balance per chunk:
                    // input (_chunks) == success (PERSON) + failed (METADATA_TMP attrition)
                    foreach (var chunkResult in result.ChunkResults)
                    {
                        if (chunkResult.Reconciliation != null)
                            org.ohdsi.cdm.framework.desktop.ReconciliationReporter.Report(chunkResult.Reconciliation, $"{nameof(Program)}.Validation");
                    }

                    Console.WriteLine($"IsValid: {result.IsValid}");
                    Console.WriteLine($"Chunks validated: {result.ChunkFilesValidated}");
                    Console.WriteLine($"Chunks with errors: {result.ChunksWithErrors}");
                    Console.WriteLine($"Person count: {result.TotalPersons}");
                    Console.WriteLine($"Reconciliation: input={result.TotalInput} == success={result.TotalSuccess} + failed={result.TotalFailed} " +
                                      $"(difference={result.TotalInput - result.TotalSuccess - result.TotalFailed}); unbalanced chunks={result.UnbalancedChunks}");

                    var failOnUnbalancedLoad = !bool.TryParse(configuration.GetSection("AppSettings")["failOnUnbalancedLoad"], out var failOnUnbalanced)
                        || failOnUnbalanced;

                    if (!result.IsValid)
                    {
                        org.ohdsi.cdm.framework.desktop.Logger.Write(
                            org.ohdsi.cdm.framework.desktop.Enums.LogMessageTypes.Error,
                            $"Post-load validation failed: {result.ChunksWithErrors} chunk(s) with errors, {result.UnbalancedChunks} unbalanced " +
                            $"(input={result.TotalInput}, success={result.TotalSuccess}, failed={result.TotalFailed}). See EtlReconciliation/EtlLog.",
                            source: $"{nameof(Program)}.Validation");

                        if (failOnUnbalancedLoad)
                        {
                            Console.WriteLine("Stopping before the merge step because the load is not balanced " +
                                              "(set AppSettings:failOnUnbalancedLoad=false to continue anyway).");
                            return -1;
                        }
                    }
                }

                // Data quality gate: do not merge a CDM in which an Error-severity intermediate check failed.
                if (!skipMerge && failOnDataQualityError && !DataQualityGatePassed(builderConnectionString))
                {
                    Console.WriteLine("Stopping before the merge step because intermediate data quality checks failed " +
                                      "(set DataQuality:failOnError=false to continue anyway).");
                    return -1;
                }

                if (skipMerge)
                {
                    Console.WriteLine("Merge step was skipped");
                }
                else
                {
                    var tables = new[]
                    {
                        "METADATA",
                        "FACT_RELATIONSHIP"
                    };

                    var tasks = new List<Task>();

                    using (var client = CloudStorageHelper.GetAwsTriggerClient())
                    using (var tu = new TransferUtility(client))
                    {
                        foreach (var table in tables)
                        {
                            var t = tu.UploadAsync(new TransferUtilityUploadRequest
                            {
                                InputStream = new MemoryStream(),
                                BucketName = Settings.Current.CloudTriggerStorageName,
                                Key = $"{Settings.Current.GetMergeBuildingPrefix}.{table}.0.{versionId}.txt",
                                ServerSideEncryptionMethod = ServerSideEncryptionMethod.AES256,
                                StorageClass = S3StorageClass.Standard,
                            });
                            tasks.Add(t);
                        }
                    }

                    Task.WaitAll([.. tasks]);

                    var unprocessed = 0;
                    do
                    {
                        unprocessed = CloudStorageHelper.GetRunningFunctionInfo(Settings.Current.CloudTriggerStorageName, $"{Settings.Current.GetMergeBuildingPrefix}").Item1;

                        Console.WriteLine($"[Merge] Unprocessed functions={unprocessed}");

                        if (unprocessed > 0)
                        {
                            Console.WriteLine($"[Merge] unprocessed > 0, waiting 1 minutes...");
                            Thread.Sleep(TimeSpan.FromMinutes(1));
                        }
                    }
                    while (unprocessed > 0);
                }

                Console.WriteLine("DONE.");
                return Settings.Current.Building.Id.Value;
            }
            
            catch (Exception e)
            {
                org.ohdsi.cdm.framework.desktop.Logger.WriteError(e, source: $"{nameof(Program)}.{nameof(Main)}");
                throw;
            }
        }

        /// <summary>
        /// Reads the "DataQuality" section of appsettings.json (Dq* environment variables override it)
        /// into DataQualitySettings.Current. Returns whether failed Error-severity checks block the merge.
        /// </summary>
        private static bool ConfigureDataQuality(IConfiguration configuration)
        {
            var section = configuration.GetSection("DataQuality");
            var settings = new framework.common.DataQuality.DataQualitySettings();

            if (bool.TryParse(section["enabled"], out var enabled))
                settings.Enabled = enabled;

            // "thresholds": { "CONDITION_OCCURRENCE.concept_id_zero": "40", "outside_observation_period": "10" }
            foreach (var threshold in section.GetSection("thresholds").GetChildren())
                settings.ParseThresholds($"{threshold.Key}={threshold.Value}");

            // "disabledChecks": [ "PERSON.gender_concept_missing", ... ]
            foreach (var disabled in section.GetSection("disabledChecks").GetChildren())
                settings.ParseDisabled(disabled.Value);

            // environment variables win (same names as for Lambda / Azure)
            var environment = framework.common.DataQuality.DataQualitySettings.FromEnvironment();
            if (Environment.GetEnvironmentVariable("DqEnabled") != null)
                settings.Enabled = environment.Enabled;
            foreach (var pair in environment.ThresholdOverrides)
                settings.ThresholdOverrides[pair.Key] = pair.Value;
            foreach (var id in environment.DisabledChecks)
                settings.DisabledChecks.Add(id);

            framework.common.DataQuality.DataQualitySettings.Current = settings;

            Console.WriteLine(settings.Enabled
                ? $"[DataQuality] intermediate checks enabled ({framework.common.DataQuality.ChunkDataQualityChecker.Catalogue.Count} checks, " +
                  $"{settings.ThresholdOverrides.Count} threshold override(s), {settings.DisabledChecks.Count} disabled)"
                : "[DataQuality] intermediate checks disabled");

            return !bool.TryParse(section["failOnError"], out var failOnError) || failOnError;
        }

        /// <summary>
        /// True when no Error-severity intermediate check failed for this building (as recorded in
        /// EtlDataQuality by every builder that writes to the central database).
        /// </summary>
        private static bool DataQualityGatePassed(string builderConnectionString)
        {
            try
            {
                var failed = new DbDataQuality(builderConnectionString).GetFailedChecks(Settings.Current.Building.Id.Value);
                if (failed.Count == 0)
                {
                    Console.WriteLine("[DataQuality] no failed intermediate checks recorded for this building");
                    return true;
                }

                org.ohdsi.cdm.framework.desktop.Logger.Write(
                    org.ohdsi.cdm.framework.desktop.Enums.LogMessageTypes.Error,
                    $"Intermediate data quality checks failed for {failed.Count} check(s): {string.Join(" | ", failed)}. See EtlDataQuality.",
                    source: $"{nameof(Program)}.DataQualityGate");

                return false;
            }
            catch (Exception e)
            {
                Console.WriteLine($"[DataQuality] could not read EtlDataQuality ({e.Message}) - gate skipped");
                return true;
            }
        }

        /// <summary>
        /// Reads the "Notification" section of appsettings.json; anything left empty falls back to
        /// the Notify* environment variables (recommended for NotifySmtpPassword).
        /// </summary>
        private static framework.desktop.Notifications.NotificationSettings ReadNotificationSettings(IConfiguration configuration)
        {
            var section = configuration.GetSection("Notification");
            var settings = new framework.desktop.Notifications.NotificationSettings();

            // "recipients": [ "Support_team@Test.com", ... ]  or  "recipients": "a@x.com; b@x.com"
            foreach (var recipient in section.GetSection("recipients").GetChildren())
                framework.desktop.Notifications.NotificationSettings.AddRecipient(settings.Recipients, recipient.Value);

            if (settings.Recipients.Count == 0)
                settings.Recipients = framework.desktop.Notifications.NotificationSettings.ParseRecipients(section["recipients"]);

            static string Value(string v) => string.IsNullOrWhiteSpace(v) ? null : v;

            settings.From = Value(section["from"]);
            settings.SmtpHost = Value(section["smtpHost"]);
            settings.SmtpUser = Value(section["smtpUser"]);
            settings.SmtpPassword = Value(section["smtpPassword"]);
            settings.EnvironmentName = Value(section["environment"]);

            if (int.TryParse(section["smtpPort"], out var port)) settings.SmtpPort = port;
            if (bool.TryParse(section["smtpEnableSsl"], out var ssl)) settings.SmtpEnableSsl = ssl;
            if (int.TryParse(section["smtpTimeoutSeconds"], out var timeout)) settings.SmtpTimeoutSeconds = timeout;
            if (int.TryParse(section["dedupWindowMinutes"], out var dedup)) settings.DedupWindowMinutes = dedup;
            if (int.TryParse(section["maxPerHour"], out var max)) settings.MaxPerHour = max;

            settings.ApplyEnvironmentOverrides();
            return settings;
        }
    }
}