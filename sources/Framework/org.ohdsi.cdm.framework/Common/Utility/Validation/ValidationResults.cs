namespace org.ohdsi.cdm.framework.Common.Utility.Validation
{
    public enum ValidationIssueType
    {
        ChunkFileMissing,
        ChunkFileEmpty,
        SliceObjectsMissing,
        UnexpectedPersonIdInRawFile,
        PersonWithoutSliceId,
        DuplicatedPersonId,
        MissingPersonId,
        ObjectReadFailed,
        UnsupportedObjectKey,
        ParseFailed,
        Exception
    }

    public sealed record ValidationIssue(
        ValidationIssueType Type,
        int BuildingId,
        int? ChunkId,
        int? SliceId,
        long? PersonId,
        string Message);

    public enum PersonValidationProblemType
    {
        WithoutSliceId,
        Duplicated,
        Missing
    }

    public sealed record PersonValidationProblem(
        long PersonId,
        int? SliceId,
        int InPersonFilesCount,
        int InMetadataFilesCount,
        PersonValidationProblemType Type);

    public sealed record PersonValidationCounts(
        int Total,
        int Correct,
        int WithoutSliceId,
        int Duplicated,
        int Missing)
    {
        public bool IsValid => WithoutSliceId == 0 && Duplicated == 0 && Missing == 0;
    }

    public sealed record SliceValidationResult(
        string VendorName,
        int BuildingId,
        int ChunkId,
        int SliceId,
        int PersonObjectCount,
        int MetadataObjectCount,
        int PersonRowsRead,
        int MetadataRowsRead,
        int UnexpectedPersonIdsCount,
        IReadOnlyList<ValidationIssue> Issues,
        TimeSpan Elapsed)
    {
        public bool IsValid => Issues.Count == 0;
    }

    public sealed record ChunkValidationResult(
        string VendorName,
        int BuildingId,
        int ChunkId,
        int PersonsInChunkFile,
        int SlicesChecked,
        PersonValidationCounts Counts,
        IReadOnlyList<SliceValidationResult> SliceResults,
        IReadOnlyList<PersonValidationProblem> PersonProblems,
        IReadOnlyList<ValidationIssue> Issues,
        TimeSpan Elapsed)
    {
        /// <summary>
        /// Post-load primary-key balance: input (_chunks) == success (PERSON) + failed (METADATA_TMP).
        /// Null only when the chunk could not be read at all (that case is already reported in Issues).
        /// </summary>
        public ReconciliationResult? Reconciliation { get; init; }

        public bool IsValid => Counts.IsValid
            && Issues.Count == 0
            && SliceResults.All(s => s.IsValid)
            && (Reconciliation?.IsBalanced ?? true);
    }

    public sealed record BuildingValidationResult(
        string VendorName,
        int BuildingId,
        int TotalChunkFilesFound,
        int ChunkFilesValidated,
        int ChunkFilesSkipped,
        int ActualSlicesCount,
        IReadOnlyList<ChunkValidationResult> ChunkResults,
        IReadOnlyList<ValidationIssue> Issues,
        TimeSpan Elapsed)
    {
        public int ChunksWithErrors => ChunkResults.Count(c => !c.IsValid);

        public int TotalPersons => ChunkResults.Sum(c => c.PersonsInChunkFile);

        public int UnbalancedChunks => ChunkResults.Count(c => c.Reconciliation is { IsBalanced: false });

        public long TotalInput => ChunkResults.Sum(c => c.Reconciliation?.InputCount ?? 0);

        public long TotalSuccess => ChunkResults.Sum(c => c.Reconciliation?.SuccessCount ?? 0);

        public long TotalFailed => ChunkResults.Sum(c => c.Reconciliation?.FailedCount ?? 0);

        public bool IsValid => Issues.Count == 0 && ChunkResults.All(c => c.IsValid);
    }

    public sealed record PersonIdValidationResult(
        string VendorName,
        int BuildingId,
        int ChunkId,
        long PersonId,
        bool Found,
        int? SliceId,
        IReadOnlyList<ValidationIssue> Issues,
        TimeSpan Elapsed)
    {
        public bool IsValid => Found && Issues.Count == 0;
    }

    internal sealed class PersonSliceCounters
    {
        public int InPersonFilesCount { get; set; }

        public int InMetadataFilesCount { get; set; }
    }
}