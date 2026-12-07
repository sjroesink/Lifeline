using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using Npgsql;

namespace Life;

record StudySeries(Guid Source, string Dataset, string Metric, string Unit);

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
    StudySeries? Series = null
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
    internal const string RecoveryMethod = "phase-mean-block7-v2";
    internal const string SeriesMethod = "phase-mean-series-day-median-block7-v1";
    internal const string HeadacheMethod = "phase-headache-days-block7-v1";
    internal const string RatingMethod = "phase-journal-day-median-block7-v1";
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

    internal static ExperimentPhase[] Plan(ExperimentInput p)
    {
        int baseline = p.ChangeStart.DayNumber - p.BaselineStart.DayNumber,
            change = p.EndDay.DayNumber - p.ChangeStart.DayNumber + 1;
        bool validOutcome = p.Series is { } series
            ? p.Outcome == "series" && series.Source != Guid.Empty && !string.IsNullOrWhiteSpace(series.Dataset)
                && !string.IsNullOrWhiteSpace(series.Metric) && series.Unit != null
            : p.Outcome != null && (Metrics.ContainsKey(p.Outcome) || JournalStudyOutcomes.Ratings.Contains(p.Outcome) || p.Outcome == "headache-days");
        if (
            string.IsNullOrWhiteSpace(p.Name)
            || p.Name.Length > 160
            || !validOutcome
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
                "Check the outcome, phase dates, cycles and washout length (maximum 730 days)."
            );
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
        var phases = Plan(input);
        int version = expected + 1;
        if (expected > 0 && string.IsNullOrWhiteSpace(input.Reason))
            throw new ArgumentException("Record why the protocol changed.");
        await using var c = await db.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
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
            await c.ExecuteAsync(
                "UPDATE analysis_experiments SET name=@name,baseline_start=@baselineStart,change_start=@changeStart,end_day=@endDay WHERE id=@id",
                args,
                tx
            );
        }
        if (input.Series is { } selected && !await c.ExecuteScalarAsync<bool>("""
            SELECT EXISTS(SELECT FROM points p WHERE source_id=@source AND dataset=@dataset AND metric=@metric
                AND unit=@unit AND value > '-Infinity'::float8 AND value < 'Infinity'::float8
                AND NOT EXISTS(SELECT FROM excluded_days x WHERE x.source_id=p.source_id AND x.day=p.day))
            """, selected, tx))
        {
            // An amendment can retain a previously selected series after its observations have been erased.
            var old = expected == 0 ? null : await c.QuerySingleAsync<string>(
                "SELECT definition::text FROM experiment_protocols WHERE experiment_id=@id AND version=@expected",
                new { id, expected }, tx);
            if (old == null || Read<ExperimentInput>(old).Series != selected)
                throw new ArgumentException("Choose a series with a numeric measurement.");
        }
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

    static async Task<IResult> Report(Guid id, int version, bool? includeJournalPeriods, NpgsqlDataSource db, TimeZoneInfo zone, CancellationToken ct)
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
        var series = definition.Series;
        var outcome = definition.Outcome;
        var (daily, expression, unit, method) = outcome switch
        {
            "series" => (DailySeries.Query, "median", series!.Unit, SeriesMethod),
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
        var sourceLabel = series == null ? null : await c.QuerySingleOrDefaultAsync<string>(
            "SELECT label FROM sources WHERE id=@source", new { series.Source }, tx);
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
                    row.Value,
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
        StudySummary Summary(string arm, Func<StudyPoint, bool>? keep = null)
        {
            var all = points.Where(p => p.Arm == arm).ToArray();
            var kept = all.Where(p =>
                    p.Day <= today
                    && !p.Washout
                    && (keep == null || keep(p))
                )
                .ToArray();
            return new(
                all.Length,
                all.Count(p => p.Day > today),
                kept.Count(p => p.Value.HasValue),
                kept.Count(p => p.Value == null),
                all.Count(p => p.Washout),
                kept.Count(p => p.Adherence == "met"),
                kept.Count(p => p.Adherence != "unknown"),
                kept.Average(p => p.Value)
            );
        }
        static bool CheckInIncluded(StudyPoint p) => !p.Illness && !p.Travel && p.Adherence != "missed";
        var a = Summary("A");
        var b = Summary("B");
        var cleanA = Summary("A", CheckInIncluded);
        var cleanB = Summary("B", CheckInIncluded);
        static double? Difference(StudySummary a, StudySummary b) =>
            a.Available >= 5 && b.Available >= 5 ? b.Mean - a.Mean : null;
        var uncertainty = StudyStatistics.BlockInterval(
            points.Where(p => p.Day <= today).ToArray()
        );
        JournalSensitivity? journalSensitivity = null;
        if (includeJournalPeriods == true)
        {
            var until = phases[^1].End < today ? phases[^1].End : today;
            var days = await JournalPeriods.Read(c, tx, phases[0].Start, until, zone, now, ct);
            bool Included(StudyPoint p) => CheckInIncluded(p) && !days.ContainsKey(p.Day);
            var journalA = Summary("A", Included);
            var journalB = Summary("B", Included);
            journalSensitivity = new(days, journalA, journalB, Difference(journalA, journalB), "check-in-and-journal-periods-v1");
        }
        await tx.CommitAsync();
        return Results.Ok(
            new
            {
                id,
                version,
                definition,
                phases,
                points,
                unit,
                differenceUnit = outcome == "headache-days" ? "percentage-points" : unit,
                sourceLabel,
                baseline = a,
                intervention = b,
                difference = Difference(a, b),
                sensitivity = new
                {
                    baseline = cleanA,
                    intervention = cleanB,
                    difference = Difference(cleanA, cleanB),
                },
                uncertainty,
                journalSensitivity,
                method,
            }
        );
    }

    sealed record JournalSensitivity(Dictionary<DateOnly, JournalPeriods.Flags> Days, StudySummary Baseline,
        StudySummary Intervention, double? Difference, string Method);
}
