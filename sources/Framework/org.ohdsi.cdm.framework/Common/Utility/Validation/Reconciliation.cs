using org.ohdsi.cdm.framework.common.Omop;

namespace org.ohdsi.cdm.framework.Common.Utility.Validation
{
    /// <summary>
    /// Where the balance check was done.
    /// </summary>
    public enum ReconciliationStage
    {
        /// <summary>
        /// In-process, inside the builder (Lambda / Azure Function / desktop chunk builder), counting
        /// only persons whose output has actually been handed to the saver (written).
        /// </summary>
        Load,

        /// <summary>
        /// After the load, from what was actually persisted: the input keys in the _chunks file
        /// against the keys found in the PERSON (success) and METADATA_TMP (failed) output.
        /// </summary>
        PostLoad
    }

    /// <summary>
    /// Primary-key balance for one unit of work (chunk / slice / attempt):
    ///
    ///     input PK count == success PK count + failed PK count
    ///
    /// where "success" = the person was written to PERSON and "failed" = the person was rejected
    /// and written to METADATA_TMP with an attrition reason. "Discarded drug count" rows in
    /// METADATA_TMP are informational (the person itself is still loaded) and never count as failed.
    ///
    /// The equation alone can hide offsetting errors (one person missing + one person written
    /// twice still adds up), so <see cref="IsBalanced"/> also requires no overlap, no unaccounted
    /// input keys, no unexpected output keys and no duplicated output rows.
    /// </summary>
    public sealed record ReconciliationResult(
        ReconciliationStage Stage,
        int? BuildingId,
        int? ChunkId,
        string? SliceId,
        int? Attempt,
        long InputCount,
        long SuccessCount,
        long FailedCount,
        long SuccessRowCount,
        long FailedRowCount,
        long OverlapCount,
        long UnaccountedCount,
        long UnexpectedCount,
        long PendingCount,
        IReadOnlyList<long> SampleUnaccountedIds)
    {
        public const int SampleSize = 20;

        /// <summary>Input - (Success + Failed). Zero when the equation holds.</summary>
        public long Difference => InputCount - (SuccessCount + FailedCount);

        public bool IsBalanced =>
            Difference == 0
            && OverlapCount == 0
            && UnaccountedCount == 0
            && UnexpectedCount == 0
            && SuccessRowCount == SuccessCount
            && FailedRowCount == FailedCount;

        public string Describe()
        {
            var text =
                $"{Stage} reconciliation {(IsBalanced ? "BALANCED" : "NOT BALANCED")} | " +
                $"input={InputCount} == success={SuccessCount} + failed={FailedCount} (difference={Difference}) | " +
                $"overlap={OverlapCount}; unaccounted={UnaccountedCount}; unexpected={UnexpectedCount}; " +
                $"successRows={SuccessRowCount}; failedRows={FailedRowCount}";

            if (PendingCount > 0)
                text += $"; builtNotYetSaved={PendingCount}";

            if (SampleUnaccountedIds.Count > 0)
                text += $" | sample unaccounted PersonIds: {string.Join(",", SampleUnaccountedIds)}";

            return text;
        }

        /// <summary>
        /// True when this attrition means the person was rejected (goes to METADATA_TMP instead of PERSON).
        /// </summary>
        public static bool IsFailure(Attrition attrition) =>
            attrition != Attrition.None && attrition != Attrition.DiscardedDrugCount;

        /// <summary>
        /// Post-load reconciliation computed from the per-person counters the validator gathers
        /// while scanning the PERSON / METADATA_TMP output of a chunk.
        /// </summary>
        public static ReconciliationResult FromPostLoad(
            int buildingId,
            int chunkId,
            IEnumerable<PersonValidationInfo> inputPersons,
            long unexpectedCount)
        {
            long input = 0, success = 0, failed = 0, successRows = 0, failedRows = 0, overlap = 0, unaccounted = 0;
            var sample = new List<long>();

            foreach (var person in inputPersons)
            {
                input++;

                var inPerson = person.InPersonFilesCount ?? 0;
                var inMetadata = person.InMetadataFilesCount ?? 0;

                successRows += inPerson;
                failedRows += inMetadata;

                if (inPerson > 0) success++;
                if (inMetadata > 0) failed++;
                if (inPerson > 0 && inMetadata > 0) overlap++;

                if (inPerson == 0 && inMetadata == 0)
                {
                    unaccounted++;
                    if (sample.Count < SampleSize)
                        sample.Add(person.PersonId);
                }
            }

            return new ReconciliationResult(
                ReconciliationStage.PostLoad,
                buildingId,
                chunkId,
                null,
                null,
                input,
                success,
                failed,
                successRows,
                failedRows,
                overlap,
                unaccounted,
                unexpectedCount,
                0,
                sample);
        }
    }

    /// <summary>
    /// In-process ledger used by the chunk builders. Every person handed to
    /// <c>PersonBuilder.Build</c> is registered with its outcome; the outcome only counts once the
    /// output has been saved (<see cref="CommitSaved"/>), so persons built but not yet written (e.g.
    /// a Lambda that times out and resumes from its restore point) are not reported as loaded.
    /// </summary>
    public sealed class ReconciliationLedger
    {
        [Flags]
        private enum Outcome : byte
        {
            None = 0,
            Success = 1,
            Failed = 2
        }

        private readonly object _sync = new();
        private readonly Dictionary<long, Outcome> _committed = [];
        private readonly List<(long PersonId, Outcome Outcome)> _pending = [];
        private long _successRows;
        private long _failedRows;

        /// <summary>
        /// Records the result of building one person.
        /// </summary>
        /// <param name="personId">Input primary key.</param>
        /// <param name="attrition">Value returned by PersonBuilder.Build.</param>
        /// <param name="personWritten">Whether a PERSON row for this key was added to the chunk data.</param>
        public void RegisterBuilt(long personId, Attrition attrition, bool personWritten)
        {
            var outcome = Outcome.None;

            if (personWritten)
                outcome |= Outcome.Success;

            if (ReconciliationResult.IsFailure(attrition))
                outcome |= Outcome.Failed;

            lock (_sync)
            {
                _pending.Add((personId, outcome));
            }
        }

        /// <summary>
        /// Call right after the chunk data holding the registered persons was written.
        /// </summary>
        public void CommitSaved()
        {
            lock (_sync)
            {
                foreach (var (personId, outcome) in _pending)
                {
                    if ((outcome & Outcome.Success) != 0) _successRows++;
                    if ((outcome & Outcome.Failed) != 0) _failedRows++;

                    _committed[personId] = _committed.TryGetValue(personId, out var existing)
                        ? existing | outcome
                        : outcome;
                }

                _pending.Clear();
            }
        }

        /// <summary>
        /// Call when the registered persons are finished with but their output was NOT written
        /// (e.g. the save step was skipped). They still count as input, but as neither success nor
        /// failed, so the balance check reports them as unaccounted instead of silently dropping them.
        /// </summary>
        public void CommitNotSaved()
        {
            lock (_sync)
            {
                foreach (var (personId, _) in _pending)
                {
                    if (!_committed.ContainsKey(personId))
                        _committed[personId] = Outcome.None;
                }

                _pending.Clear();
            }
        }

        public ReconciliationResult GetResult(int? buildingId, int? chunkId, string? sliceId, int? attempt)
        {
            lock (_sync)
            {
                long success = 0, failed = 0, overlap = 0, unaccounted = 0;
                var sample = new List<long>();

                foreach (var (personId, outcome) in _committed)
                {
                    var isSuccess = (outcome & Outcome.Success) != 0;
                    var isFailed = (outcome & Outcome.Failed) != 0;

                    if (isSuccess) success++;
                    if (isFailed) failed++;
                    if (isSuccess && isFailed) overlap++;

                    if (!isSuccess && !isFailed)
                    {
                        unaccounted++;
                        if (sample.Count < ReconciliationResult.SampleSize)
                            sample.Add(personId);
                    }
                }

                return new ReconciliationResult(
                    ReconciliationStage.Load,
                    buildingId,
                    chunkId,
                    sliceId,
                    attempt,
                    _committed.Count,
                    success,
                    failed,
                    _successRows,
                    _failedRows,
                    overlap,
                    unaccounted,
                    0,
                    _pending.Count,
                    sample);
            }
        }

        /// <summary>
        /// True if a PERSON row for <paramref name="personId"/> was appended to <paramref name="persons"/>
        /// at or after <paramref name="fromIndex"/> (i.e. by the Build call that just ran).
        /// </summary>
        public static bool PersonAdded(IReadOnlyList<Person> persons, int fromIndex, long personId)
        {
            for (var i = fromIndex; i < persons.Count; i++)
            {
                if (persons[i].PersonId == personId)
                    return true;
            }

            return false;
        }
    }
}
