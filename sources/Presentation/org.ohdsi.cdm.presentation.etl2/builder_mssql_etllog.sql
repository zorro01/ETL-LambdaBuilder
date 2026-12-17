-- Run against the database pointed to by the "Builder" connection string when it targets a
-- shared SQL Server instance. SQLite builder.db creates the same table automatically.
IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name = 'EtlMonitor')
BEGIN
    CREATE TABLE [dbo].[EtlMonitor](
        [MonitorId]          [bigint] IDENTITY(1,1) NOT NULL PRIMARY KEY,
        [EventType]          [varchar](30) NOT NULL,
        [BuildingId]         [int] NULL,
        [ChunkId]            [int] NULL,
        [PersonId]           [bigint] NULL,
        [SliceId]            [varchar](50) NULL,
        [Attempt]            [int] NULL,
        [Stage]              [varchar](20) NULL,
        [Level]              [varchar](10) NULL,
        [Severity]           [varchar](10) NULL,
        [Status]             [varchar](20) NULL,
        [Source]             [varchar](200) NULL,
        [Message]            [nvarchar](4000) NULL,
        [Exception]          [nvarchar](4000) NULL,
        [TableName]          [varchar](100) NULL,
        [CheckName]          [varchar](100) NULL,
        [CheckId]            [varchar](200) NULL,
        [Pattern]            [nvarchar](1000) NULL,
        [TotalCount]         [bigint] NULL,
        [FailedCount]        [bigint] NULL,
        [FailedPercent]      [float] NULL,
        [ThresholdPercent]   [float] NULL,
        [InputCount]         [bigint] NULL,
        [SuccessCount]       [bigint] NULL,
        [SuccessRowCount]    [bigint] NULL,
        [FailedRowCount]     [bigint] NULL,
        [OverlapCount]       [bigint] NULL,
        [UnaccountedCount]   [bigint] NULL,
        [UnexpectedCount]    [bigint] NULL,
        [PendingCount]       [bigint] NULL,
        [IsBalanced]         [int] NULL,
        [SampleIds]          [nvarchar](4000) NULL,
        [NotificationKey]    [varchar](64) NULL,
        [Subject]            [nvarchar](400) NULL,
        [Recipients]         [nvarchar](1000) NULL,
        [MachineName]        [varchar](100) NOT NULL,
        [CreatedAt]          [datetime] NOT NULL
    );

    CREATE INDEX [IX_EtlMonitor_Building_Created] ON [dbo].[EtlMonitor] ([BuildingId], [CreatedAt]);
    CREATE INDEX [IX_EtlMonitor_EventType_Status] ON [dbo].[EtlMonitor] ([EventType], [Status], [CreatedAt]);
    CREATE INDEX [IX_EtlMonitor_Chunk_Created] ON [dbo].[EtlMonitor] ([ChunkId], [CreatedAt]);
END
