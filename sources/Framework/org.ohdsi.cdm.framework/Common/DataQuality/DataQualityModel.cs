namespace org.ohdsi.cdm.framework.common.DataQuality
{
    public enum DataQualitySeverity
    {
        /// <summary>Fails the check: logged as Error (support team notified), can block the merge step.</summary>
        Error,

        /// <summary>Logged as Warning only.</summary>
        Warning
    }

    public enum DataQualityStatus
    {
        Pass,
        Warn,
        Fail
    }

    /// <summary>
    /// One intermediate data quality rule, evaluated on the transformed records of a batch before
    /// they are written (PreLoad).
    /// </summary>
    /// <param name="Table">CDM table the rule applies to, e.g. CONDITION_OCCURRENCE.</param>
    /// <param name="Name">Rule name, e.g. end_before_start.</param>
    /// <param name="ThresholdPercent">
    /// Maximum tolerated % of failing records. 0 means any failing record fails the check.
    /// </param>
    public sealed record DataQualityCheck(
        string Table,
        string Name,
        string Description,
        DataQualitySeverity Severity,
        double ThresholdPercent)
    {
        /// <summary>TABLE.name, e.g. CONDITION_OCCURRENCE.end_before_start.</summary>
        public string Id => $"{Table}.{Name}";
    }

    public sealed record DataQualityResult(
        string Stage,
        int? BuildingId,
        int? ChunkId,
        string? SliceId,
        int? Attempt,
        DataQualityCheck Check,
        double ThresholdPercent,
        long TotalCount,
        long FailedCount,
        IReadOnlyList<long> SamplePersonIds)
    {
        public double FailedPercent => TotalCount == 0 ? 0 : FailedCount * 100.0 / TotalCount;

        public DataQualityStatus Status =>
            FailedCount == 0 || FailedPercent <= ThresholdPercent
                ? DataQualityStatus.Pass
                : Check.Severity == DataQualitySeverity.Error
                    ? DataQualityStatus.Fail
                    : DataQualityStatus.Warn;

        public string Describe()
        {
            var text =
                $"Data quality check {Status.ToString().ToUpperInvariant()}: {Check.Id} - {Check.Description} | " +
                $"failed {FailedCount} of {TotalCount} ({FailedPercent:0.###}%), threshold {ThresholdPercent:0.###}%";

            if (SamplePersonIds.Count > 0)
                text += $" | sample PersonIds: {string.Join(",", SamplePersonIds)}";

            return text;
        }
    }

    /// <summary>
    /// Process-wide settings for the intermediate checks: on/off, per-check thresholds, disabled checks.
    ///
    /// Overrides use the check id (TABLE.name) or just the rule name to apply to every table, e.g.
    /// "CONDITION_OCCURRENCE.concept_id_zero=40; outside_observation_period=10".
    /// </summary>
    public sealed class DataQualitySettings
    {
        public const string EnvironmentPrefix = "Dq";

        public static DataQualitySettings Current { get; set; } = new();

        public bool Enabled { get; set; } = true;

        public Dictionary<string, double> ThresholdOverrides { get; } = new(StringComparer.OrdinalIgnoreCase);

        public HashSet<string> DisabledChecks { get; } = new(StringComparer.OrdinalIgnoreCase);

        public bool IsDisabled(DataQualityCheck check) =>
            DisabledChecks.Contains(check.Id) || DisabledChecks.Contains(check.Name);

        public double GetThreshold(DataQualityCheck check)
        {
            if (ThresholdOverrides.TryGetValue(check.Id, out var byId))
                return byId;

            if (ThresholdOverrides.TryGetValue(check.Name, out var byName))
                return byName;

            return check.ThresholdPercent;
        }

        /// <summary>"id=percent; id=percent" (also accepts ',' as separator).</summary>
        public void ParseThresholds(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return;

            foreach (var pair in value.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = pair.Split('=', 2);
                if (parts.Length == 2
                    && double.TryParse(parts[1].Trim(), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out var threshold))
                {
                    ThresholdOverrides[parts[0].Trim()] = threshold;
                }
                else
                {
                    Console.WriteLine($"[DataQuality] ignoring invalid threshold override '{pair}' (expected id=percent)");
                }
            }
        }

        /// <summary>"id; id" (also accepts ',').</summary>
        public void ParseDisabled(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return;

            foreach (var id in value.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries))
                DisabledChecks.Add(id.Trim());
        }

        /// <summary>
        /// Reads DqEnabled, DqThresholds, DqDisabledChecks (AWS Lambda / Azure Functions).
        /// </summary>
        public static DataQualitySettings FromEnvironment()
        {
            var settings = new DataQualitySettings();

            if (bool.TryParse(Environment.GetEnvironmentVariable(EnvironmentPrefix + "Enabled"), out var enabled))
                settings.Enabled = enabled;

            settings.ParseThresholds(Environment.GetEnvironmentVariable(EnvironmentPrefix + "Thresholds"));
            settings.ParseDisabled(Environment.GetEnvironmentVariable(EnvironmentPrefix + "DisabledChecks"));

            return settings;
        }
    }
}
