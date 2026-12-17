using org.ohdsi.cdm.framework.Common.Utility.Validation;
using org.ohdsi.cdm.framework.desktop.Helpers;
using org.ohdsi.cdm.framework.desktop.Settings;
using System;
using System.Linq;
using System.Timers;

namespace org.ohdsi.cdm.presentation.etl.Monitor
{
    class ChunkStateController : IDisposable
    {
        private readonly Timer _timer = new();
        private int _ckeckCount = 0;
        private readonly int _chunkId;
        private DateTime _previousLastModified = DateTime.MinValue;
        private int _previousCount = 0;

        public ChunkState State { get; private set; }

        public ChunkStateController(int chunkId)
        {
            _chunkId = chunkId;
        }

        public void Start()
        {
            SetState(ChunkState.Running, forceWrite: true);

            _timer.Elapsed += new ElapsedEventHandler(OnTimedEvent);
            _timer.Interval = 300 * 1000;
            _timer.Enabled = true;

            Console.WriteLine($">  {DateTime.Now:t} | ChunkId={_chunkId} {State}");
        }

        private void OnTimedEvent(object source, ElapsedEventArgs e)
        {
            try
            {
                _ckeckCount++;

                Console.WriteLine($"> {DateTime.Now:t} | Checking ChunkId={_chunkId}... (Attempt {_ckeckCount})");
                var lastModified = DateTime.MinValue;

                var prefix = $"{Settings.Current.GetCDMBuildingPrefix}.{_chunkId}.";
                
                var info = CloudStorageHelper.GetRunningFunctionInfo(Settings.Current.CloudTriggerStorageName, prefix);
                var count = info.Item1;
                lastModified = info.Item2;
                framework.desktop.Logger.WriteMonitorEvent("ChunkProgress", "Running",
                    $"PendingSlices={count}; LastModifiedUtc={lastModified:O}; Check={_ckeckCount}",
                    _chunkId, Settings.Current.Building.Id, nameof(ChunkStateController));

                if (info.Item1 == 0)
                {
                    _timer.Enabled = false;
                    
                    Validate();
                    return;
                }

                Console.WriteLine($"> {DateTime.Now:t} | {_chunkId} - not processed slices {count} | {prefix}");
                Console.WriteLine($"> {DateTime.Now:t} | ChunkId={_chunkId} - {count} slices were not processed | PreviouLastModified={_previousLastModified:t} LastModified={lastModified:t} | {_previousCount} {info.Item1}");

                if (_ckeckCount >= 10 || _previousCount == count && _previousLastModified == lastModified)
                {
                    if (_ckeckCount >= 6)
                    {
                        _timer.Enabled = false;
                        SetState(ChunkState.Timeout);
                        framework.desktop.Logger.Write(framework.desktop.Enums.LogMessageTypes.Error,
                            $"ChunkId={_chunkId} timed out: {count} slice(s) still not processed after {_ckeckCount} checks",
                            _chunkId, source: $"{nameof(ChunkStateController)}.{nameof(OnTimedEvent)}");
                        return;
                    }
                }

                _previousLastModified = lastModified;
                _previousCount = count;
            }
            catch (Exception ex)
            {
                framework.desktop.Logger.WriteError(ex, _chunkId, source: $"{nameof(ChunkStateController)}.{nameof(OnTimedEvent)}");
                SetState(ChunkState.Error);
            }
        }
        private void Validate()
        {
            SetState(ChunkState.Validating);
            try
            {
                var validation = new Validation(Settings.Current.CloudStorageKey,
                    Settings.Current.CloudStorageSecret,
                    Settings.Current.CloudStorageName,
                    Settings.Current.CDMFolder,
                    Settings.Current.Building.Vendor, 
                    Settings.Current.Building.Id.Value);

                validation.GetS3InfoForValidation();
                var result = validation.ValidateBuildingId([_chunkId]);

                var chunkResult = result.ChunkResults.Count > 0 ? result.ChunkResults[0] : null;

                // Post-load primary-key balance for this chunk:
                // input (_chunks) == success (PERSON) + failed (METADATA_TMP attrition).
                // An unbalanced chunk makes IsValid false, so it is marked Invalid below.
                if (chunkResult?.Reconciliation != null)
                    framework.desktop.ReconciliationReporter.Report(chunkResult.Reconciliation,
                        $"{nameof(ChunkStateController)}.{nameof(Validate)}");

                if (chunkResult != null && chunkResult.IsValid && result.IsValid)
                {
                    SetState(ChunkState.Valid);
                }
                else
                {
                    SetState(ChunkState.Invalid);

                    // An unbalanced chunk was already reported (and notified) by the reconciliation
                    // above; only report here when it is invalid for another reason.
                    if (chunkResult?.Reconciliation is not { IsBalanced: false })
                        framework.desktop.Logger.Write(framework.desktop.Enums.LogMessageTypes.Error,
                            DescribeInvalid(chunkResult, result),
                            _chunkId, source: $"{nameof(ChunkStateController)}.{nameof(Validate)}");
                }
            }
            catch (Exception ex)
            {
                framework.desktop.Logger.WriteError(ex, _chunkId, source: $"{nameof(ChunkStateController)}.{nameof(Validate)}");
                SetState(ChunkState.Error);
            }
        }

        private void SetState(ChunkState state, bool forceWrite = false)
        {
            if (State == state && !forceWrite)
                return;

            State = state;
            framework.desktop.Logger.WriteMonitorEvent("ChunkState", state.ToString(),
                $"ChunkId={_chunkId} transitioned to {state}",
                _chunkId, Settings.Current.Building.Id, nameof(ChunkStateController));
        }

        private string DescribeInvalid(ChunkValidationResult chunkResult, BuildingValidationResult result)
        {
            if (chunkResult == null)
                return $"ChunkId={_chunkId} failed post-load validation: no validation result (chunk file missing or empty)";

            var issues = chunkResult.Issues.Concat(result.Issues)
                .Take(3)
                .Select(i => $"{i.Type}: {i.Message}");

            return $"ChunkId={_chunkId} failed post-load validation: " +
                   $"duplicated={chunkResult.Counts.Duplicated}, missing={chunkResult.Counts.Missing}, " +
                   $"withoutSlice={chunkResult.Counts.WithoutSliceId}, issues={chunkResult.Issues.Count}" +
                   (chunkResult.Issues.Count + result.Issues.Count > 0 ? " | " + string.Join(" | ", issues) : "");
        }

        public void Dispose()
        {
            _timer.Dispose();
        }
    }
}