using org.ohdsi.cdm.framework.common.Builder;
using org.ohdsi.cdm.framework.common.Omop;
using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;

namespace org.ohdsi.cdm.framework.common.DataQuality
{
    /// <summary>
    /// Intermediate ("PreLoad") data quality checks: run on the transformed CDM records of each
    /// batch right before they are written, in every builder (AWS Lambda, Azure Functions, desktop).
    /// Problems are caught per chunk/slice while the batch is still in memory, instead of only after
    /// the whole CDM has been loaded (DataQualityDashboard).
    ///
    /// The checker only counts; it never changes or drops records. Results accumulate over all
    /// batches saved by one chunk part and are reported once via <see cref="GetResults"/>.
    /// </summary>
    public sealed class ChunkDataQualityChecker
    {
        public const string Stage = "PreLoad";

        private const int SampleSize = 10;
        private const int MinYear = 1850;

        private static readonly string[] EventTables =
        [
            "VISIT_OCCURRENCE", "VISIT_DETAIL", "CONDITION_OCCURRENCE", "DRUG_EXPOSURE",
            "PROCEDURE_OCCURRENCE", "DEVICE_EXPOSURE", "MEASUREMENT", "OBSERVATION"
        ];

        /// <summary>Every check, with its default severity and threshold (% of failing records tolerated).</summary>
        public static IReadOnlyList<DataQualityCheck> Catalogue { get; } = BuildCatalogue();

        private static readonly Dictionary<string, DataQualityCheck> CatalogueById =
            Catalogue.ToDictionary(c => c.Id, StringComparer.OrdinalIgnoreCase);

        private static readonly IReadOnlyDictionary<string, string> TableCollections =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["PERSON"] = nameof(ChunkData.Persons),
                ["DEATH"] = nameof(ChunkData.Deaths),
                ["NOTE"] = nameof(ChunkData.Note),
                ["NOTE_NLP"] = nameof(ChunkData.NoteNlp),
                ["EPISODE"] = nameof(ChunkData.Episode),
                ["EPISODE_EVENT"] = nameof(ChunkData.EpisodeEvent),
                ["OBSERVATION_PERIOD"] = nameof(ChunkData.ObservationPeriods),
                ["PAYER_PLAN_PERIOD"] = nameof(ChunkData.PayerPlanPeriods),
                ["CONDITION_OCCURRENCE"] = nameof(ChunkData.ConditionOccurrences),
                ["DRUG_EXPOSURE"] = nameof(ChunkData.DrugExposures),
                ["PROCEDURE_OCCURRENCE"] = nameof(ChunkData.ProcedureOccurrences),
                ["OBSERVATION"] = nameof(ChunkData.Observations),
                ["MEASUREMENT"] = nameof(ChunkData.Measurements),
                ["VISIT_OCCURRENCE"] = nameof(ChunkData.VisitOccurrences),
                ["VISIT_DETAIL"] = nameof(ChunkData.VisitDetails),
                ["CONDITION_ERA"] = nameof(ChunkData.ConditionEra),
                ["DRUG_ERA"] = nameof(ChunkData.DrugEra),
                ["COHORT"] = nameof(ChunkData.Cohort),
                ["DEVICE_EXPOSURE"] = nameof(ChunkData.DeviceExposure),
                ["COST"] = nameof(ChunkData.Cost),
                ["FACT_RELATIONSHIP"] = nameof(ChunkData.FactRelationships)
            };

        private readonly object _sync = new();
        private readonly Dictionary<string, Counter> _counters = new(StringComparer.OrdinalIgnoreCase);
        private readonly DataQualitySettings _settings;
        private readonly List<ConfiguredRegexRule> _regexRules;
        private readonly List<DataQualityCheck> _checks;

        public ChunkDataQualityChecker(DataQualitySettings? settings = null)
        {
            _settings = settings ?? DataQualitySettings.Current;
            _regexRules = _settings.RegexRules.Select(CreateRegexRule).ToList();
            _checks = Catalogue.Concat(_regexRules.Select(r => r.Check)).ToList();
        }

        private static List<DataQualityCheck> BuildCatalogue()
        {
            var e = DataQualitySeverity.Error;
            var w = DataQualitySeverity.Warning;

            var checks = new List<DataQualityCheck>
            {
                new("PERSON", "duplicate_person_id", "PERSON_ID appears more than once", e, 0),
                new("PERSON", "invalid_year_of_birth", $"YEAR_OF_BIRTH missing, before {MinYear} or in the future", e, 0),
                new("PERSON", "gender_concept_missing", "GENDER_CONCEPT_ID missing or 0", w, 1),
                new("PERSON", "no_observation_period", "person has no OBSERVATION_PERIOD", e, 0),

                new("OBSERVATION_PERIOD", "orphan_person", "PERSON_ID not in PERSON", e, 0),
                new("OBSERVATION_PERIOD", "invalid_start_date", "start date missing/unparseable or before " + MinYear, e, 0),
                new("OBSERVATION_PERIOD", "end_before_start", "end date before start date", e, 0),
                new("OBSERVATION_PERIOD", "overlapping_periods", "overlaps another period of the same person", w, 0),

                new("DEATH", "orphan_person", "PERSON_ID not in PERSON", e, 0),
                new("DEATH", "invalid_start_date", "death date missing/unparseable or before " + MinYear, e, 0),
                new("DEATH", "multiple_deaths_per_person", "more than one DEATH row for the person", e, 0),
                new("DEATH", "before_birth", "death before year of birth", w, 0),
                new("DEATH", "start_in_future", "death date in the future", w, 0),

                new("PAYER_PLAN_PERIOD", "orphan_person", "PERSON_ID not in PERSON", e, 0),
                new("PAYER_PLAN_PERIOD", "invalid_start_date", "start date missing/unparseable or before " + MinYear, e, 0),
                new("PAYER_PLAN_PERIOD", "end_before_start", "end date before start date", e, 0),

                new("DRUG_EXPOSURE", "negative_quantity", "QUANTITY < 0", w, 0),
                new("DRUG_EXPOSURE", "negative_days_supply", "DAYS_SUPPLY < 0", w, 0),
                new("MEASUREMENT", "range_low_above_high", "RANGE_LOW > RANGE_HIGH", w, 0),
            };

            foreach (var table in EventTables)
            {
                checks.Add(new(table, "orphan_person", "PERSON_ID not in PERSON", e, 0));
                checks.Add(new(table, "invalid_start_date", "start date missing/unparseable or before " + MinYear, e, 0));
                checks.Add(new(table, "end_before_start", "end date before start date", e, 0));
                checks.Add(new(table, "start_in_future", "start date in the future", w, 0));
                checks.Add(new(table, "before_birth", "start date before year of birth", w, 1));
                checks.Add(new(table, "outside_observation_period", "start date outside every OBSERVATION_PERIOD of the person", w, 5));
                checks.Add(new(table, "concept_id_zero", "standard concept id is 0 (unmapped)", w, 25));

                if (table != "VISIT_OCCURRENCE")
                    checks.Add(new(table, "visit_not_found", "VISIT_OCCURRENCE_ID does not exist for the person", e, 0));
            }

            return checks;
        }

        /// <summary>
        /// The "Era" vendor only recomputes DRUG_ERA / CONDITION_ERA from an existing CDM and emits
        /// placeholder PERSON rows (no year of birth, gender or observation period), so the CDM
        /// checks don't apply to it.
        /// </summary>
        public static bool AppliesTo(string? vendorName) =>
            !string.Equals(vendorName, "Era", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Evaluates one batch of transformed records (call right before it is saved).
        /// </summary>
        public void Evaluate(ChunkData? data)
        {
            if (data == null || !_settings.Enabled)
                return;

            lock (_sync)
            {
                try
                {
                    if (data.Persons != null)
                        EvaluateCore(data);

                    EvaluateRegexRules(data);
                }
                catch (Exception e)
                {
                    // A problem in the checks themselves must never fail the chunk build.
                    Console.WriteLine($"[DataQuality] checks could not be evaluated for ChunkId={data.ChunkId}: {e.Message}");
                }
            }
        }

        private void EvaluateCore(ChunkData data)
        {
            var today = DateTime.UtcNow.Date;
            var future = today.AddDays(1);

            // ---- PERSON
            var persons = new Dictionary<long, Person>(data.Persons.Count);
            var duplicate = Get("PERSON", "duplicate_person_id");
            var yob = Get("PERSON", "invalid_year_of_birth");
            var gender = Get("PERSON", "gender_concept_missing");

            foreach (var p in data.Persons)
            {
                duplicate?.Add(!persons.TryAdd(p.PersonId, p), p.PersonId);
                yob?.Add(!p.YearOfBirth.HasValue || p.YearOfBirth < MinYear || p.YearOfBirth > today.Year, p.PersonId);
                gender?.Add(!p.GenderConceptId.HasValue || p.GenderConceptId == 0, p.PersonId);
            }

            // ---- OBSERVATION_PERIOD
            var periods = new Dictionary<long, List<(DateTime Start, DateTime End)>>();
            var opOrphan = Get("OBSERVATION_PERIOD", "orphan_person");
            var opStart = Get("OBSERVATION_PERIOD", "invalid_start_date");
            var opEnd = Get("OBSERVATION_PERIOD", "end_before_start");

            foreach (var op in Safe(data.ObservationPeriods))
            {
                opOrphan?.Add(!persons.ContainsKey(op.PersonId), op.PersonId);
                opStart?.Add(InvalidDate(op.StartDate), op.PersonId);
                opEnd?.Add(EndBeforeStart(op), op.PersonId);

                if (!periods.TryGetValue(op.PersonId, out var list))
                {
                    list = [];
                    periods.Add(op.PersonId, list);
                }

                list.Add((op.StartDate, op.GetEndDate()));
            }

            var overlap = Get("OBSERVATION_PERIOD", "overlapping_periods");
            if (overlap != null)
            {
                foreach (var (personId, list) in periods)
                {
                    list.Sort((a, b) => a.Start.CompareTo(b.Start));
                    for (var i = 0; i < list.Count; i++)
                        overlap.Add(i > 0 && list[i].Start <= list[i - 1].End, personId);
                }
            }

            var noPeriod = Get("PERSON", "no_observation_period");
            foreach (var personId in persons.Keys)
                noPeriod?.Add(!periods.ContainsKey(personId), personId);

            // ---- VISITS (for references from other tables)
            var visits = new HashSet<(long PersonId, long VisitId)>();
            foreach (var v in Safe(data.VisitOccurrences))
                visits.Add((v.PersonId, v.Id));

            // ---- EVENT TABLES
            CheckEvents("VISIT_OCCURRENCE", data.VisitOccurrences, persons, periods, visits, today, future);
            CheckEvents("VISIT_DETAIL", data.VisitDetails, persons, periods, visits, today, future);
            CheckEvents("CONDITION_OCCURRENCE", data.ConditionOccurrences, persons, periods, visits, today, future);
            CheckEvents("DRUG_EXPOSURE", data.DrugExposures, persons, periods, visits, today, future);
            CheckEvents("PROCEDURE_OCCURRENCE", data.ProcedureOccurrences, persons, periods, visits, today, future);
            CheckEvents("DEVICE_EXPOSURE", data.DeviceExposure, persons, periods, visits, today, future);
            CheckEvents("MEASUREMENT", data.Measurements, persons, periods, visits, today, future);
            CheckEvents("OBSERVATION", data.Observations, persons, periods, visits, today, future);

            var negativeQuantity = Get("DRUG_EXPOSURE", "negative_quantity");
            var negativeDaysSupply = Get("DRUG_EXPOSURE", "negative_days_supply");
            foreach (var d in Safe(data.DrugExposures))
            {
                negativeQuantity?.Add(d.Quantity < 0, d.PersonId);
                negativeDaysSupply?.Add(d.DaysSupply < 0, d.PersonId);
            }

            var range = Get("MEASUREMENT", "range_low_above_high");
            foreach (var m in Safe(data.Measurements))
                range?.Add(m.RangeLow.HasValue && m.RangeHigh.HasValue && m.RangeLow > m.RangeHigh, m.PersonId);

            // ---- DEATH
            var deathOrphan = Get("DEATH", "orphan_person");
            var deathDate = Get("DEATH", "invalid_start_date");
            var deathMultiple = Get("DEATH", "multiple_deaths_per_person");
            var deathBeforeBirth = Get("DEATH", "before_birth");
            var deathFuture = Get("DEATH", "start_in_future");
            var deaths = new HashSet<long>();

            foreach (var death in Safe(data.Deaths))
            {
                deathOrphan?.Add(!persons.ContainsKey(death.PersonId), death.PersonId);
                deathDate?.Add(InvalidDate(death.StartDate), death.PersonId);
                deathMultiple?.Add(!deaths.Add(death.PersonId), death.PersonId);
                deathBeforeBirth?.Add(BeforeBirth(persons, death.PersonId, death.StartDate), death.PersonId);
                deathFuture?.Add(death.StartDate >= future, death.PersonId);
            }

            // ---- PAYER_PLAN_PERIOD
            var ppOrphan = Get("PAYER_PLAN_PERIOD", "orphan_person");
            var ppStart = Get("PAYER_PLAN_PERIOD", "invalid_start_date");
            var ppEnd = Get("PAYER_PLAN_PERIOD", "end_before_start");

            foreach (var pp in Safe(data.PayerPlanPeriods))
            {
                ppOrphan?.Add(!persons.ContainsKey(pp.PersonId), pp.PersonId);
                ppStart?.Add(InvalidDate(pp.StartDate), pp.PersonId);
                ppEnd?.Add(EndBeforeStart(pp), pp.PersonId);
            }
        }

        private void CheckEvents<T>(string table, IEnumerable<T>? records, Dictionary<long, Person> persons,
            Dictionary<long, List<(DateTime Start, DateTime End)>> periods, HashSet<(long, long)> visits,
            DateTime today, DateTime future) where T : Entity
        {
            if (records == null)
                return;

            var orphan = Get(table, "orphan_person");
            var start = Get(table, "invalid_start_date");
            var end = Get(table, "end_before_start");
            var inFuture = Get(table, "start_in_future");
            var beforeBirth = Get(table, "before_birth");
            var outside = Get(table, "outside_observation_period");
            var conceptZero = Get(table, "concept_id_zero");
            var visit = table == "VISIT_OCCURRENCE" ? null : Get(table, "visit_not_found");

            foreach (var r in records)
            {
                var invalidStart = InvalidDate(r.StartDate);

                orphan?.Add(!persons.ContainsKey(r.PersonId), r.PersonId);
                start?.Add(invalidStart, r.PersonId);
                end?.Add(EndBeforeStart(r), r.PersonId);
                inFuture?.Add(r.StartDate >= future, r.PersonId);
                beforeBirth?.Add(!invalidStart && BeforeBirth(persons, r.PersonId, r.StartDate), r.PersonId);
                outside?.Add(!invalidStart && !InObservation(periods, r.PersonId, r.StartDate), r.PersonId);
                conceptZero?.Add(r.ConceptId == 0, r.PersonId);

                visit?.Add(r.VisitOccurrenceId is > 0 && !visits.Contains((r.PersonId, r.VisitOccurrenceId.Value)),
                    r.PersonId);
            }
        }

        private static ConfiguredRegexRule CreateRegexRule(RegexDataQualityRule rule)
        {
            var table = rule.Table.Trim().ToUpperInvariant();
            if (!TableCollections.TryGetValue(table, out var collectionName))
                throw new InvalidDataException($"Regex rule references unsupported CDM table '{rule.Table}'.");

            var collection = typeof(ChunkData).GetProperty(collectionName)
                ?? throw new InvalidOperationException($"ChunkData collection '{collectionName}' was not found.");
            var recordType = collection.PropertyType.GetGenericArguments().Single();
            var fieldName = Normalize(rule.Field);
            var field = recordType.GetProperties()
                .SingleOrDefault(p => Normalize(p.Name) == fieldName);

            if (field == null)
                throw new InvalidDataException($"Regex rule field '{rule.Field}' was not found on CDM table '{table}'.");

            var personId = recordType.GetProperties()
                .SingleOrDefault(p => string.Equals(p.Name, "PersonId", StringComparison.OrdinalIgnoreCase));
            var check = new DataQualityCheck(table, $"regex_{rule.Field.Trim()}",
                $"Value of {rule.Field} must match the configured regular expression",
                rule.Severity, rule.ThresholdPercent, rule.Field.Trim(), rule.Pattern);
            var regex = new Regex(rule.Pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

            return new ConfiguredRegexRule(rule, collection, field, personId, check, regex);
        }

        private void EvaluateRegexRules(ChunkData data)
        {
            foreach (var rule in _regexRules)
            {
                if (_settings.IsDisabled(rule.Check))
                    continue;

                if (rule.Collection.GetValue(data) is not IEnumerable records)
                    continue;

                if (!_counters.TryGetValue(rule.Check.Id, out var counter))
                {
                    counter = new Counter(rule.Check);
                    _counters.Add(rule.Check.Id, counter);
                }

                foreach (var record in records)
                {
                    if (record == null)
                        continue;

                    var rawValue = rule.Field.GetValue(record);
                    var text = rawValue switch
                    {
                        null => string.Empty,
                        IFormattable value => value.ToString(null, CultureInfo.InvariantCulture) ?? string.Empty,
                        _ => rawValue.ToString() ?? string.Empty
                    };

                    var matches = false;
                    try
                    {
                        matches = rule.Regex.IsMatch(text);
                    }
                    catch (RegexMatchTimeoutException)
                    {
                        Console.WriteLine($"[DataQuality] regex timed out for {rule.Check.Id}; value treated as invalid");
                    }

                    var personId = rule.PersonId?.GetValue(record);
                    counter.Add(!matches,
                        personId == null ? null : Convert.ToInt64(personId, CultureInfo.InvariantCulture));
                }
            }
        }

        private static string Normalize(string value) =>
            new(value.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

        /// <summary>
        /// DataRecordExtensions.GetDateTime turns missing/unparseable source dates into
        /// DateTime.MinValue silently - this is where that becomes visible.
        /// </summary>
        private static bool InvalidDate(DateTime date) => date == DateTime.MinValue || date.Year < MinYear;

        private static bool EndBeforeStart(Entity e) =>
            e.EndDate.HasValue && e.EndDate.Value != DateTime.MinValue && e.EndDate.Value.Date < e.StartDate.Date;

        private static bool BeforeBirth(Dictionary<long, Person> persons, long personId, DateTime date) =>
            persons.TryGetValue(personId, out var person)
            && person.YearOfBirth.HasValue
            && date.Year < person.YearOfBirth.Value;

        private static bool InObservation(Dictionary<long, List<(DateTime Start, DateTime End)>> periods, long personId,
            DateTime date)
        {
            if (!periods.TryGetValue(personId, out var list))
                return false;

            foreach (var (start, end) in list)
            {
                if (date.Date >= start.Date && date.Date <= end.Date)
                    return true;
            }

            return false;
        }

        private static IEnumerable<T> Safe<T>(IEnumerable<T>? items) => items ?? Array.Empty<T>();

        private Counter? Get(string table, string name)
        {
            var id = $"{table}.{name}";

            if (_counters.TryGetValue(id, out var counter))
                return counter;

            if (!CatalogueById.TryGetValue(id, out var check) || _settings.IsDisabled(check))
                return null;

            counter = new Counter(check);
            _counters.Add(id, counter);
            return counter;
        }

        /// <summary>
        /// One result per check that saw at least one record (in catalogue order).
        /// </summary>
        public IReadOnlyList<DataQualityResult> GetResults(int? buildingId, int? chunkId, string? sliceId, int? attempt)
        {
            lock (_sync)
            {
                return _checks
                    .Where(c => _counters.TryGetValue(c.Id, out var counter) && counter.Total > 0)
                    .Select(c =>
                    {
                        var counter = _counters[c.Id];
                        return new DataQualityResult(Stage, buildingId, chunkId, sliceId, attempt, c,
                            _settings.GetThreshold(c), counter.Total, counter.Failed, counter.Samples.ToList());
                    })
                    .ToList();
            }
        }

        private sealed class Counter(DataQualityCheck check)
        {
            public DataQualityCheck Check { get; } = check;
            public long Total { get; private set; }
            public long Failed { get; private set; }
            public List<long> Samples { get; } = [];

            public void Add(bool failed, long personId)
                => Add(failed, (long?)personId);

            public void Add(bool failed, long? personId)
            {
                Total++;

                if (!failed)
                    return;

                Failed++;

                if (personId.HasValue && Samples.Count < SampleSize && !Samples.Contains(personId.Value))
                    Samples.Add(personId.Value);
            }
        }

        private sealed record ConfiguredRegexRule(
            RegexDataQualityRule Rule,
            PropertyInfo Collection,
            PropertyInfo Field,
            PropertyInfo? PersonId,
            DataQualityCheck Check,
            Regex Regex);
    }
}
