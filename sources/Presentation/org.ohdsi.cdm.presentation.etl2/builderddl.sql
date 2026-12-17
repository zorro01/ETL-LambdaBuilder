CREATE TABLE [Chunk](
	[Id] [int] NOT NULL,
	[BuildingId] [int] NOT NULL,
	[BuilderId] [int] NULL,
	[Created] [datetime] NULL,
	[Started] [datetime] NULL,
	[Ended] [datetime] NULL,
	[Failed] [datetime] NULL
);

CREATE TABLE [BuildingSettings](
	[BuildingId] INTEGER PRIMARY KEY AUTOINCREMENT,
	[SourceConnectionString] [nvarchar](250) NOT NULL,
	[DestinationConnectionString] [nvarchar](250) NOT NULL,
	[VocabularyConnectionString] [nvarchar](250) NOT NULL,
	[Vendor] [nvarchar](50) NOT NULL,
	[BatchSize] [int] NOT NULL
);

-- Central log table: every Info/Warning/Error raised through org.ohdsi.cdm.framework.desktop.Logger
-- (desktop builder, and any other host that opts in via Logger.Configure(...), e.g. Lambda/Azure)
-- is written here, in addition to the console, so the whole pipeline can be monitored/queried from
-- one place instead of scattered per-process console/CloudWatch/Application Insights logs.
CREATE TABLE [EtlLog](
	[BuildingId] [int] NULL,
	[ChunkId] [int] NULL,
	[PersonId] [bigint] NULL,
	[Level] [nvarchar](10) NOT NULL,
	[Source] [nvarchar](200) NULL,
	[Message] [nvarchar](4000) NULL,
	[Exception] [nvarchar](4000) NULL,
	[MachineName] [nvarchar](100) NULL,
	[CreatedAt] [datetime] NOT NULL
);
-- Central reconciliation table: one row per primary-key balance check
--   InputCount == SuccessCount (PERSON) + FailedCount (METADATA_TMP attrition)
-- Stage = 'Load' (in-process, inside the builder, per chunk/slice/attempt) or
--         'PostLoad' (after the load, from the persisted output vs the _chunks input file).
CREATE TABLE [EtlReconciliation](
	[BuildingId] [int] NULL,
	[ChunkId] [int] NULL,
	[SliceId] [nvarchar](50) NULL,
	[Attempt] [int] NULL,
	[Stage] [nvarchar](20) NOT NULL,
	[InputCount] [bigint] NOT NULL,
	[SuccessCount] [bigint] NOT NULL,
	[FailedCount] [bigint] NOT NULL,
	[SuccessRowCount] [bigint] NOT NULL,
	[FailedRowCount] [bigint] NOT NULL,
	[OverlapCount] [bigint] NOT NULL,
	[UnaccountedCount] [bigint] NOT NULL,
	[UnexpectedCount] [bigint] NOT NULL,
	[PendingCount] [bigint] NOT NULL,
	[IsBalanced] [int] NOT NULL,
	[SampleUnaccountedIds] [nvarchar](4000) NULL,
	[MachineName] [nvarchar](100) NULL,
	[CreatedAt] [datetime] NOT NULL
);

-- Central notification audit: every support-team notification (Sent / Failed). Also used to
-- de-duplicate and rate-limit notifications across processes (parallel Lambdas, several machines).
CREATE TABLE [EtlNotification](
	[NotificationKey] [nvarchar](64) NOT NULL,
	[BuildingId] [int] NULL,
	[ChunkId] [int] NULL,
	[Subject] [nvarchar](400) NULL,
	[Recipients] [nvarchar](1000) NULL,
	[Status] [nvarchar](20) NOT NULL,
	[Error] [nvarchar](4000) NULL,
	[MachineName] [nvarchar](100) NULL,
	[SentAt] [datetime] NOT NULL
);

-- Intermediate data quality results: checks run on the transformed records of every batch right
-- before they are written (Stage = 'PreLoad'). One row per check that found at least one bad record.
CREATE TABLE [EtlDataQuality](
	[BuildingId] [int] NULL,
	[ChunkId] [int] NULL,
	[SliceId] [nvarchar](50) NULL,
	[Attempt] [int] NULL,
	[Stage] [nvarchar](20) NOT NULL,
	[CheckId] [nvarchar](100) NOT NULL,
	[TableName] [nvarchar](50) NOT NULL,
	[CheckName] [nvarchar](50) NOT NULL,
	[Severity] [nvarchar](10) NOT NULL,
	[TotalCount] [bigint] NOT NULL,
	[FailedCount] [bigint] NOT NULL,
	[FailedPercent] [float] NOT NULL,
	[ThresholdPercent] [float] NOT NULL,
	[Status] [nvarchar](10) NOT NULL,
	[SamplePersonIds] [nvarchar](1000) NULL,
	[MachineName] [nvarchar](100) NULL,
	[CreatedAt] [datetime] NOT NULL
);
