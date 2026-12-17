CREATE TABLE IF NOT EXISTS [Chunk](
	[Id] [int] NOT NULL,
	[BuildingId] [int] NOT NULL,
	[BuilderId] [int] NULL,
	[Created] [datetime] NULL,
	[Started] [datetime] NULL,
	[Ended] [datetime] NULL,
	[Failed] [datetime] NULL
);

CREATE TABLE IF NOT EXISTS [BuildingSettings](
	[BuildingId] INTEGER PRIMARY KEY AUTOINCREMENT,
	[SourceConnectionString] [nvarchar](250) NOT NULL,
	[DestinationConnectionString] [nvarchar](250) NOT NULL,
	[VocabularyConnectionString] [nvarchar](250) NOT NULL,
	[Vendor] [nvarchar](50) NOT NULL,
	[BatchSize] [int] NOT NULL
);

-- Unified append-only ETL event table. EventType distinguishes log, load state, run metadata,
-- reconciliation, notification, and data-quality records; columns are populated as applicable.
CREATE TABLE IF NOT EXISTS [EtlMonitor](
	[MonitorId] INTEGER PRIMARY KEY AUTOINCREMENT,
	[EventType] [nvarchar](30) NOT NULL,
	[BuildingId] [int] NULL,
	[ChunkId] [int] NULL,
	[PersonId] [bigint] NULL,
	[SliceId] [nvarchar](50) NULL,
	[Attempt] [int] NULL,
	[Stage] [nvarchar](20) NULL,
	[Level] [nvarchar](10) NULL,
	[Severity] [nvarchar](10) NULL,
	[Status] [nvarchar](20) NULL,
	[Source] [nvarchar](200) NULL,
	[Message] [nvarchar](4000) NULL,
	[Exception] [nvarchar](4000) NULL,
	[TableName] [nvarchar](100) NULL,
	[CheckName] [nvarchar](100) NULL,
	[CheckId] [nvarchar](200) NULL,
	[Pattern] [nvarchar](1000) NULL,
	[TotalCount] [bigint] NULL,
	[FailedCount] [bigint] NULL,
	[FailedPercent] [float] NULL,
	[ThresholdPercent] [float] NULL,
	[InputCount] [bigint] NULL,
	[SuccessCount] [bigint] NULL,
	[SuccessRowCount] [bigint] NULL,
	[FailedRowCount] [bigint] NULL,
	[OverlapCount] [bigint] NULL,
	[UnaccountedCount] [bigint] NULL,
	[UnexpectedCount] [bigint] NULL,
	[PendingCount] [bigint] NULL,
	[IsBalanced] [int] NULL,
	[SampleIds] [nvarchar](4000) NULL,
	[NotificationKey] [nvarchar](64) NULL,
	[Subject] [nvarchar](400) NULL,
	[Recipients] [nvarchar](1000) NULL,
	[MachineName] [nvarchar](100) NOT NULL,
	[CreatedAt] [datetime] NOT NULL
);
CREATE INDEX IF NOT EXISTS [IX_EtlMonitor_Building_Created] ON [EtlMonitor] ([BuildingId], [CreatedAt]);
CREATE INDEX IF NOT EXISTS [IX_EtlMonitor_EventType_Status] ON [EtlMonitor] ([EventType], [Status], [CreatedAt]);
CREATE INDEX IF NOT EXISTS [IX_EtlMonitor_Chunk_Created] ON [EtlMonitor] ([ChunkId], [CreatedAt]);
