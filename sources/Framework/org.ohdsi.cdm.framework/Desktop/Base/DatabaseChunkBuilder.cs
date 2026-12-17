using org.ohdsi.cdm.framework.common.Base;
using org.ohdsi.cdm.framework.desktop.DbLayer;
using org.ohdsi.cdm.framework.desktop.Enums;
using System.Diagnostics;

namespace org.ohdsi.cdm.framework.desktop.Base
{
    public class DatabaseChunkBuilder(int chunkId, Func<IPersonBuilder> createPersonBuilder) : IChunkBuilder
    {
        #region Variables

        private readonly int _chunkId = chunkId;
        private readonly Func<IPersonBuilder> _createPersonBuilder = createPersonBuilder;

        #endregion
        #region Constructors
        #endregion

        #region Methods

        public void Process()
        {
            try
            {
                Console.WriteLine("DatabaseChunkBuilder");
                var dbChunk = new DbChunk(Settings.Settings.Current.Building.BuilderConnectionString);
                var part = new DatabaseChunkPart(_chunkId, _createPersonBuilder, "0", 0);

                var timer = new Stopwatch();
                timer.Start();

                part.Load();
                Logger.Write(_chunkId, LogMessageTypes.Info,
                    $"Loaded - {timer.ElapsedMilliseconds} ms | {(GC.GetTotalMemory(false) / 1024f) / 1024f} Mb");

                part.Build();
                part.Save();

                ReconciliationReporter.Report(
                    part.Reconciliation.GetResult(Settings.Settings.Current.Building.Id, _chunkId, "0", 0),
                    $"{nameof(DatabaseChunkBuilder)}.{nameof(Process)}");

                DataQualityReporter.Report(
                    part.DataQuality.GetResults(Settings.Settings.Current.Building.Id, _chunkId, "0", 0),
                    Settings.Settings.Current.Building.Id, _chunkId, "0",
                    $"{nameof(DatabaseChunkBuilder)}.{nameof(Process)}");

                dbChunk.ChunkComplete(_chunkId, Settings.Settings.Current.Building.Id.Value);
                Logger.Write(_chunkId, LogMessageTypes.Info, $"ChunkId={_chunkId} was complete");
            }
            catch (Exception e)
            {
                Logger.WriteError(_chunkId, e);

                throw;
            }
        }
        #endregion
    }
}
