-- Optional: run this against the database pointed to by the "Builder" connection string
-- (appsettings.json -> ConnectionStrings:Builder) instead of the default local builder.db/SQLite
-- file, when that connection string targets a shared SQL Server instance (e.g. several build
-- machines/Lambda/Azure Functions are expected to log into the SAME central database).
--
-- builderddl.sql (SQLite) already creates the equivalent tables (EtlLog, EtlReconciliation, EtlNotification, EtlDataQuality) automatically for the default,
-- single-machine, local builder.db setup - this script is only needed for a shared SQL Server.

IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name = 'EtlLog')
BEGIN
    CREATE TABLE [dbo].[EtlLog](
        [LogId]       [bigint] IDENTITY(1,1) NOT NULL PRIMARY KEY,
        [BuildingId]  [int] NULL,
        [ChunkId]     [int] NULL,
        [PersonId]    [bigint] NULL,
        [Level]       [varchar](10) NOT NULL,
        [Source]      [varchar](200) NULL,
        [Message]     [nvarchar](4000) NULL,
        [Exception]   [nvarchar](4000) NULL,
        [MachineName] [varchar](100) NULL,
        [CreatedAt]   [datetime] NOT NULL
    );

    CREATE INDEX [IX_EtlLog_BuildingId_CreatedAt] ON [dbo].[EtlLog] ([BuildingId], [CreatedAt]);
    CREATE INDEX [IX_EtlLog_ChunkId] ON [dbo].[EtlLog] ([ChunkId]);
    CREATE INDEX [IX_EtlLog_Level] ON [dbo].[EtlLog] ([Level]);
END

IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name = 'EtlReconciliation')
BEGIN
    CREATE TABLE [dbo].[EtlReconciliation](
        [ReconciliationId]     [bigint] IDENTITY(1,1) NOT NULL PRIMARY KEY,
        [BuildingId]           [int] NULL,
        [ChunkId]              [int] NULL,
        [SliceId]              [varchar](50) NULL,
        [Attempt]              [int] NULL,
        [Stage]                [varchar](20) NOT NULL,
        [InputCount]           [bigint] NOT NULL,
        [SuccessCount]         [bigint] NOT NULL,
        [FailedCount]          [bigint] NOT NULL,
        [SuccessRowCount]      [bigint] NOT NULL,
        [FailedRowCount]       [bigint] NOT NULL,
        [OverlapCount]         [bigint] NOT NULL,
        [UnaccountedCount]     [bigint] NOT NULL,
        [UnexpectedCount]      [bigint] NOT NULL,
        [PendingCount]         [bigint] NOT NULL,
        [IsBalanced]           [int] NOT NULL,
        [SampleUnaccountedIds] [nvarchar](4000) NULL,
        [MachineName]          [varchar](100) NULL,
        [CreatedAt]            [datetime] NOT NULL
    );

    CREATE INDEX [IX_EtlReconciliation_BuildingId_ChunkId] ON [dbo].[EtlReconciliation] ([BuildingId], [ChunkId], [Stage]);
    CREATE INDEX [IX_EtlReconciliation_IsBalanced] ON [dbo].[EtlReconciliation] ([IsBalanced]);
END

IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name = 'EtlNotification')
BEGIN
    CREATE TABLE [dbo].[EtlNotification](
        [NotificationId]  [bigint] IDENTITY(1,1) NOT NULL PRIMARY KEY,
        [NotificationKey] [varchar](64) NOT NULL,
        [BuildingId]      [int] NULL,
        [ChunkId]         [int] NULL,
        [Subject]         [nvarchar](400) NULL,
        [Recipients]      [nvarchar](1000) NULL,
        [Status]          [varchar](20) NOT NULL,
        [Error]           [nvarchar](4000) NULL,
        [MachineName]     [varchar](100) NULL,
        [SentAt]          [datetime] NOT NULL
    );

    CREATE INDEX [IX_EtlNotification_Key_SentAt] ON [dbo].[EtlNotification] ([NotificationKey], [Status], [SentAt]);
    CREATE INDEX [IX_EtlNotification_SentAt] ON [dbo].[EtlNotification] ([Status], [SentAt]);
END

IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name = 'EtlDataQuality')
BEGIN
    CREATE TABLE [dbo].[EtlDataQuality](
        [DataQualityId]    [bigint] IDENTITY(1,1) NOT NULL PRIMARY KEY,
        [BuildingId]       [int] NULL,
        [ChunkId]          [int] NULL,
        [SliceId]          [varchar](50) NULL,
        [Attempt]          [int] NULL,
        [Stage]            [varchar](20) NOT NULL,
        [CheckId]          [varchar](100) NOT NULL,
        [TableName]        [varchar](50) NOT NULL,
        [CheckName]        [varchar](50) NOT NULL,
        [Severity]         [varchar](10) NOT NULL,
        [TotalCount]       [bigint] NOT NULL,
        [FailedCount]      [bigint] NOT NULL,
        [FailedPercent]    [float] NOT NULL,
        [ThresholdPercent] [float] NOT NULL,
        [Status]           [varchar](10) NOT NULL,
        [SamplePersonIds]  [varchar](1000) NULL,
        [MachineName]      [varchar](100) NULL,
        [CreatedAt]        [datetime] NOT NULL
    );

    CREATE INDEX [IX_EtlDataQuality_BuildingId_Status] ON [dbo].[EtlDataQuality] ([BuildingId], [Status], [CheckId]);
END
