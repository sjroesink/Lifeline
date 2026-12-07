using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using Npgsql;

namespace Life;

record StudySeries(Guid Source, string Dataset, string Metric, string Unit);
record StudyOutcome(string Outcome, StudySeries? Series = null, JournalCorrelationAxis? Journal = null);

record ExperimentInput(
    string Name,
    DateOnly BaselineStart,
    DateOnly ChangeStart,
    DateOnly EndDay,
    string Outcome = "sleep",
    string Exposure = "",
    string Schedule = "",
    int Repeats = 1,
    int WashoutDays = 0,
    bool Randomize = false,
    string Reason = "",
    StudySeries? Series = null,
    StudyOutcome[]? SecondaryOutcomes = null,
    JournalCorrelationAxis? Journal = null
);

record ExperimentPhase(string Arm, DateOnly Start, DateOnly End);

record ExperimentDay(
    int Version,
    string Adherence,
    bool Illness,
    bool Travel,
    string Note,
    int Revision = 0
);

record StudyPoint(
    DateOnly Day,
    string Arm,
    double? Value,
    bool Washout,
    string Adherence,
    bool Illness,
    bool Travel,
    string Note,
    int Revision,
    bool Conflicting = false
);

record StudySummary(
    int Planned,
    int Future,
    int Available,
    int Missing,
    int Washout,
    int Adherent,
    int Reported,
    double? Mean
);

static class Experiments
{
    const int MaximumSecondaryOutcomes = 3;
    internal const string RecoveryMethod = "phase-mean-block7-v2";
    internal const string SeriesMethod = "phase-mean-series-day-median-block7-v1";
    internal const string HeadacheMethod = "phase-headache-days-block7-v1";
    internal const string RatingMethod = "phase-journal-day-median-block7-v1";
    internal static readonly Dictionary<string, string> JournalFieldMethods = new()
    {
        ["median"] = "phase-journal-field-day-median-block7-v1",
        ["sum"] = "phase-journal-field-day-total-block7-v1",
        ["confirmed-sum"] = "phase-journal-field-confirmed-day-total-block7-v1",
    };
    static readonly Dictionary<string, (string Expression, string Unit)> Metrics = new()
    {
        ["sleep"] = ("seconds / 60.0", "min"),
        ["hrv"] = ("hrv", "ms"),
        ["rest"] = ("\"restingHeart\"", "bpm"),
        ["score"] = ("score", "score"),
    };
    const string Protocol =
        "SELECT definition::text AS definition,phases::text AS phases FROM experiment_protocols WHERE experiment_id=@id AND version=@version";

    public static void Map(RouteGroupBuilder api)
    {
        api.MapPost(
            "/experiments",
            (ExperimentInput input, NpgsqlDataSource db, CancellationToken ct) =>
                Save(Guid.NewGuid(), input, 0, db, ct)
        );
        api.MapPut(
            "/experiments/{id:guid}/protocol",
            (
                Guid id,
                ExperimentInput input,
                int version,
                NpgsqlDataSource db,
                CancellationToken ct
            ) =>
                version < 1
                    ? Task.FromResult<IResult>(Results.BadRequest())
                    : Save(id, input, version, db, ct)
        );
        api.MapGet("/experiments/{id:guid}/versions", (Guid id, NpgsqlDataSource db) =>
            Database.List(
                db,
                "SELECT version,created_at AS \"createdAt\",definition,phases FROM experiment_protocols WHERE experiment_id=@id ORDER BY version DESC",
                new { id }
            )
        );
        api.MapGet("/experiments/{id:guid}/report", Report);
        api.MapPut(
            "/experiments/{id:guid}/days/{day}",
            async (
                Guid id,
                DateOnly day,
                ExperimentDay input,
                NpgsqlDataSource db,
                TimeZoneInfo zone
            ) =>
            {
                if (
                    input.Adherence is not ("met" or "missed" or "unknown")
                    || input.Note is not { Length: <= 1000 }
                    || input.Revision < 0
                    || day
                        > DateOnly.FromDateTime(
                            TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone)
                        )
                )
                    throw new ArgumentException("Invalid daily check-in.");
                await using var c = await db.OpenConnectionAsync();
                await using var tx = await c.BeginTransactionAsync();
                await c.ExecuteAsync(
                    "SELECT id FROM analysis_experiments WHERE id=@id FOR UPDATE",
                    new { id },
                    tx
                );
                var version = await c.ExecuteScalarAsync<int?>(
                    "SELECT max(version) FROM experiment_protocols WHERE experiment_id=@id",
                    new { id },
                    tx
                );
                if (version == null)
                    return Results.NotFound();
                if (version != input.Version)
                    return Results.Conflict(
                        new { error = "The protocol has changed. Reopen the current version." }
                    );
                var phaseJson = await c.QuerySingleAsync<string>(
                    "SELECT phases::text FROM experiment_protocols WHERE experiment_id=@id AND version=@version",
                    new { id, version },
                    tx
                );
                if (!Read<ExperimentPhase[]>(phaseJson).Any(p => day >= p.Start && day <= p.End))
                    throw new ArgumentException("Choose a day within the protocol.");
                int updated;
                var args = new
                {
                    id,
                    version,
                    day,
                    input.Adherence,
                    input.Illness,
                    input.Travel,
                    input.Note,
                    input.Revision,
                };
                if (input.Revision == 0)
                    updated = await c.ExecuteAsync(
                        """
                        INSERT INTO experiment_days(experiment_id,version,day,adherence,illness,travel,note)
                        VALUES(@id,@version,@day,@adherence,@illness,@travel,@note) ON CONFLICT DO NOTHING
                        """,
                        args,
                        tx
                    );
                else
                    updated = await c.ExecuteAsync(
                        """
                        UPDATE experiment_days SET adherence=@adherence,illness=@illness,travel=@travel,note=@note,revision=revision+1
                        WHERE experiment_id=@id AND version=@version AND day=@day AND revision=@revision
                        """,
                        args,
                        tx
                    );
                if (updated != 1)
                    return Results.Conflict(
                        new { error = "This check-in has changed. Reload the report." }
                    );
                await tx.CommitAsync();
                return Results.NoContent();
            }
        );
        api.MapDelete(
            "/experiments/{id:guid}",
            async (Guid id, NpgsqlDataSource db, Privacy privacy) =>
            {
                await using var c = await db.OpenConnectionAsync();
                await using var tx = await c.BeginTransactionAsync();
                if (
                    await c.QuerySingleOrDefaultAsync<Guid?>(
                        "SELECT id FROM analysis_experiments WHERE id=@id FOR UPDATE",
                        new { id },
                        tx
                    ) == null
                )
                    return Results.NotFound();
                var marker = new Erasure(id, null, "experiment");
                await privacy.Record(marker);
                await Privacy.Apply(c, tx, marker);
                await tx.CommitAsync();
                return Results.NoContent();
            }
        );
    }

    static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json, Database.Json)!;

    static StudyOutcome[] Outcomes(ExperimentInput input) =>
        [new(input.Outcome, input.Series, input.Journal), .. (input.SecondaryOutcomes ?? [])];

    static bool ValidOutcome(StudyOutcome? choice) => choice?.Outcome switch
    {
        "series" => choice.Journal == null && choice.Series is { } series && series.Source != Guid.Empty
            && !string.IsNullOrWhiteSpace(series.Dataset) && !string.IsNullOrWhiteSpace(series.Metric) && series.Unit != null,
        "journal" => choice.Series == null && choice.Journal != null,
        { } outcome => choice.Series == null && choice.Journal == null
            && (Metrics.ContainsKey(outcome) || JournalStudyOutcomes.Ratings.Contains(outcome) || outcome == "headache-days"),
        _ => false,
    };

    static (int Baseline, int Change) ValidatePlan(ExperimentInput p)
    {
        int baseline = p.ChangeStart.DayNumber - p.BaselineStart.DayNumber,
            change = p.EndDay.DayNumber - p.ChangeStart.DayNumber + 1;
        var choices = Outcomes(p);
        if (choices.Length > MaximumSecondaryOutcomes + 1 || choices.Any(choice => !ValidOutcome(choice))
            || choices.Distinct().Count() != choices.Length)
            throw new ArgumentException("Choose a primary outcome and up to three distinct secondary outcomes.");
        foreach (var choice in choices) choice.Journal?.Validate();
        if (
            string.IsNullOrWhiteSpace(p.Name)
            || p.Name.Length > 160
            || p.Exposure is not { Length: <= 500 }
            || p.Schedule is not { Length: <= 500 }
            || p.Reason is not { Length: <= 500 }
            || baseline < 1
            || change < 1
            || p.BaselineStart.Year < 1900
            || p.EndDay.Year > 9900
            || p.Repeats is < 1 or > 12
            || p.WashoutDays < 0
            || p.WashoutDays >= Math.Min(baseline, change)
            || (long)(baseline + change) * p.Repeats > 730
        )
            throw new ArgumentException(
                "Check the phase dates, cycles and washout length (maximum 730 days)."
            );
        return (baseline, change);
    }

    static ExperimentPhase[] Plan(ExperimentInput p, int baseline, int change)
    {
        var phases = new List<ExperimentPhase>();
        var date = p.BaselineStart;
        for (int i = 0; i < p.Repeats; i++)
        {
            bool reverse = p.Randomize && RandomNumberGenerator.GetInt32(2) == 1;
            foreach (var arm in reverse ? new[] { "B", "A" } : new[] { "A", "B" })
            {
                var end = date.AddDays((arm == "A" ? baseline : change) - 1);
                phases.Add(new(arm, date, end));
                date = end.AddDays(1);
            }
        }
        return phases.ToArray();
    }

    static async Task<IResult> Save(
        Guid id,
        ExperimentInput input,
        int expected,
        NpgsqlDataSource db,
        CancellationToken ct
    )
    {
        var (baseline, change) = ValidatePlan(input);
        ExperimentPhase[]? phases = null;
        int version = expected + 1;
        if (expected > 0 && string.IsNullOrWhiteSpace(input.Reason))
            throw new ArgumentException("Record why the protocol changed.");
        await using var c = await db.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        ExperimentInput? previousInput = null;
        var args = new
        {
            id,
            input.Name,
            input.BaselineStart,
            input.ChangeStart,
            input.EndDay,
        };
        if (expected == 0)
            await c.ExecuteAsync(
                "INSERT INTO analysis_experiments(id,name,baseline_start,change_start,end_day) VALUES(@id,@name,@baselineStart,@changeStart,@endDay)",
                args,
                tx
            );
        else
        {
            if (
                await c.QuerySingleOrDefaultAsync<Guid?>(
                    "SELECT id FROM analysis_experiments WHERE id=@id FOR UPDATE",
                    args,
                    tx
                ) == null
            )
                return Results.NotFound();
            if (
                expected
                != await c.ExecuteScalarAsync<int>(
                    "SELECT max(version) FROM experiment_protocols WHERE experiment_id=@id",
                    args,
                    tx
                )
            )
                return Results.Conflict(new { error = "Another protocol version has been saved." });
            var previous = await c.QuerySingleAsync<(string Definition, string Phases)>(Protocol, new { id, version = expected }, tx);
            previousInput = Read<ExperimentInput>(previous.Definition);
            if (SameSchedule(previousInput, input)) phases = Read<ExperimentPhase[]>(previous.Phases);
            await c.ExecuteAsync(
                "UPDATE analysis_experiments SET name=@name,baseline_start=@baselineStart,change_start=@changeStart,end_day=@endDay WHERE id=@id",
                args,
                tx
            );
        }
        // A protocol amendment can retain a selected series after its observations have been erased.
        var retainedChoices = previousInput == null ? [] : Outcomes(previousInput);
        foreach (var choice in Outcomes(input))
        {
            if (choice.Journal is { } journal)
                await JournalCorrelation.SelectField(c, tx, journal, ct);
            if (choice.Series is { } selected && !retainedChoices.Contains(choice)
                && !await c.ExecuteScalarAsync<bool>("""
                    SELECT EXISTS(SELECT FROM points p WHERE source_id=@source AND dataset=@dataset AND metric=@metric
                        AND unit=@unit AND value > '-Infinity'::float8 AND value < 'Infinity'::float8
                        AND NOT EXISTS(SELECT FROM excluded_days x WHERE x.source_id=p.source_id AND x.day=p.day))
                    """, selected, tx))
                throw new ArgumentException("Choose a series with a numeric measurement.");
        }
        phases ??= Plan(input, baseline, change);
        await c.ExecuteAsync(
            """
            INSERT INTO experiment_protocols(experiment_id,version,definition,phases)
            VALUES(@id,@version,CAST(@definition AS jsonb),CAST(@phases AS jsonb))
            """,
            new
            {
                id,
                version,
                definition = JsonSerializer.Serialize(input, Database.Json),
                phases = JsonSerializer.Serialize(phases, Database.Json),
            },
            tx
        );
        await tx.CommitAsync(ct);
        return Results.Ok(new { id, version });
    }

    static bool SameSchedule(ExperimentInput first, ExperimentInput second) =>
        first.BaselineStart == second.BaselineStart && first.ChangeStart == second.ChangeStart && first.EndDay == second.EndDay
        && first.Repeats == second.Repeats && first.Randomize == second.Randomize;

    static async Task<IResult> Report(Guid id, int version, int? secondary, bool? includeJournalPeriods,
        NpgsqlDataSource db, TimeZoneInfo zone, CancellationToken ct)
    {
        await using var c = await db.OpenConnectionAsync();
        await using var tx = await c.BeginTransactionAsync(
            System.Data.IsolationLevel.RepeatableRead
        );
        var record = await c.QuerySingleOrDefaultAsync<(string Definition, string Phases)>(
            Protocol,
            new { id, version },
            tx
        );
        if (record.Definition == null)
            return Results.NotFound();
        var definition = Read<ExperimentInput>(record.Definition);
        var phases = Read<ExperimentPhase[]>(record.Phases);
        var choices = Outcomes(definition);
        if (secondary is int number && (number < 1 || number >= choices.Length))
            throw new ArgumentException("Choose a secondary outcome from this protocol version.");
        var outcomeIndex = secondary ?? 0;
        var (outcome, series, journal) = choices[outcomeIndex];
        var journalReadings = journal == null ? null
            : await JournalCorrelation.Read(c, tx, journal, phases[0].Start, phases[^1].End, zone, ct);
        var (daily, expression, unit, method) = outcome switch
        {
            "series" => (DailySeries.Query, "median", series!.Unit, SeriesMethod),
            "journal" => ("SELECT @from::date+i AS day FROM generate_series(0,@to::date-@from::date) i",
                "NULL", journalReadings!.Unit, JournalFieldMethods[journal!.Operation]),
            "headache-days" => (JournalStudyOutcomes.HeadacheQuery, "value", "%", HeadacheMethod),
            _ when JournalStudyOutcomes.Ratings.Contains(outcome) =>
                (JournalStudyOutcomes.RatingsQuery, "value", "score", RatingMethod),
            _ => (Analysis.Daily, Metrics[outcome].Expression, Metrics[outcome].Unit, RecoveryMethod)
        };
        var parameters = Analysis.Parameters(new { id, version, from = phases[0].Start, to = phases[^1].End, zone = zone.Id });
        parameters.Add("outcome", outcome);
        if (outcome == "headache-days")
        {
            var episodes = await c.QueryAsync<SymptomEpisode>(SymptomEpisode.Query(namedSymptom: false), new {
                start = Database.Midnight(phases[0].Start, zone), until = Database.Midnight(phases[^1].End.AddDays(1), zone)
            }, tx);
            parameters.Add("symptomatic", SymptomEpisode.SymptomaticDays(episodes, phases[0].Start, phases[^1].End, zone).ToArray());
        }
        if (series != null) parameters.AddDynamicParams(series);
        var sourceIds = choices.Where(choice => choice.Series != null).Select(choice => choice.Series!.Source).Distinct().ToArray();
        Dictionary<Guid, string> sourceLabels = sourceIds.Length == 0 ? []
            : (await c.QueryAsync<(Guid Id, string Label)>("SELECT id,label FROM sources WHERE id=ANY(@sourceIds)",
                new { sourceIds }, tx)).ToDictionary(row => row.Id, row => row.Label);
        var sourceLabel = series == null ? null : sourceLabels.GetValueOrDefault(series.Source);
        var rows = await c.QueryAsync<(
            DateOnly Day,
            double? Value,
            string Adherence,
            bool Illness,
            bool Travel,
            string Note,
            int Revision,
            bool Conflicting
        )>(
            "WITH daily AS ("
                + daily
                + ") SELECT daily.day,("
                + expression
                + $$"""
                )::float8 AS value,coalesce(d.adherence,'unknown'),coalesce(d.illness,false),coalesce(d.travel,false),coalesce(d.note,''),coalesce(d.revision,0),
                    {{(outcome == "headache-days" ? "daily.conflicting" : "false")}}
                FROM daily LEFT JOIN experiment_days d ON d.experiment_id=@id AND d.version=@version AND d.day=daily.day ORDER BY daily.day
                """,
            parameters,
            tx
        );
        var points = new List<StudyPoint>();
        int index = 0;
        foreach (var row in rows)
        {
            if (row.Day > phases[index].End)
                index++;
            var phase = phases[index];
            bool washout =
                index > 0
                && phases[index - 1].Arm != phase.Arm
                && row.Day.DayNumber - phase.Start.DayNumber < definition.WashoutDays;
            points.Add(
                new(
                    row.Day,
                    phase.Arm,
                    journalReadings == null ? row.Value : journalReadings.Values[row.Day.DayNumber - phases[0].Start.DayNumber],
                    washout,
                    row.Adherence,
                    row.Illness,
                    row.Travel,
                    row.Note,
                    row.Revision,
                    row.Conflicting
                )
            );
        }
        var now = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(now, zone));
        StudySummary Summary(string arm, Func<StudyPoint, bool>? keep = null) => StudyStatistics.Summarize(points, arm, today, keep);
        static bool CheckInIncluded(StudyPoint p) => !p.Illness && !p.Travel && p.Adherence != "missed";
        var a = Summary("A");
        var b = Summary("B");
        var cleanA = Summary("A", CheckInIncluded);
        var cleanB = Summary("B", CheckInIncluded);
        var uncertainty = phases.Length == 2 ? StudyStatistics.BlockInterval(
            points.Where(p => p.Day <= today).ToArray()
        ) : null;
        JournalSensitivity? journalSensitivity = null;
        Func<StudyPoint, bool>? includeJournal = null;
        if (includeJournalPeriods == true)
        {
            var until = phases[^1].End < today ? phases[^1].End : today;
            var days = await JournalPeriods.Read(c, tx, phases[0].Start, until, zone, now, ct);
            includeJournal = p => CheckInIncluded(p) && !days.ContainsKey(p.Day);
            var journalA = Summary("A", includeJournal);
            var journalB = Summary("B", includeJournal);
            journalSensitivity = new(days, journalA, journalB, StudyStatistics.Difference(journalA, journalB), "check-in-and-journal-periods-v1");
        }
        await tx.CommitAsync();
        return Results.Ok(
            new
            {
                id,
                version,
                definition,
                outcomeIndex,
                phases,
                points,
                unit,
                differenceUnit = outcome == "headache-days" ? "percentage-points" : unit,
                sourceLabel,
                sourceLabels,
                baseline = a,
                intervention = b,
                difference = StudyStatistics.Difference(a, b),
                sensitivity = new
                {
                    baseline = cleanA,
                    intervention = cleanB,
                    difference = StudyStatistics.Difference(cleanA, cleanB),
                },
                uncertainty,
                journalSensitivity,
                cycleComparison = StudyStatistics.CompareCycles(phases, points, today, CheckInIncluded, includeJournal),
                method,
            }
        );
    }

    sealed record JournalSensitivity(Dictionary<DateOnly, JournalPeriods.Flags> Days, StudySummary Baseline,
        StudySummary Intervention, double? Difference, string Method);
}
