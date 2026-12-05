namespace Life;

internal sealed record GoogleTimelineGap(DateOnly From, DateOnly To, int Days);
internal sealed record GoogleTimelineYear(int Year, int RecordedDays, int ImportableDays, int DuplicateDays, int ExcludedDays);
internal sealed record GoogleTimelineCoverage(int RecordedDays, int TotalDays, int GapCount, int YearCount,
    IReadOnlyList<GoogleTimelineGap> Gaps, IReadOnlyList<GoogleTimelineYear> Years)
{
    // Merge ranges for each start day before aggregating, so dense location signals don't expand into a row per covered day.
    internal const string Ctes = """
        , local_records AS (
            SELECT (to_timestamp(start_ms / 1000.0) AT TIME ZONE @calendarZone)::date AS first_day,
                (to_timestamp(greatest(start_ms,end_ms-1) / 1000.0) AT TIME ZONE @calendarZone)::date + 1 AS after_day,
                duplicate, excluded
            FROM classified
        ), local_ranges AS (
            SELECT first_day, max(after_day) AS source_end,
                max(after_day) FILTER (WHERE NOT (duplicate OR excluded)) AS import_end,
                max(after_day) FILTER (WHERE duplicate AND NOT excluded) AS duplicate_end,
                max(after_day) FILTER (WHERE excluded) AS excluded_end
            FROM local_records GROUP BY first_day
        ), coverage AS (
            SELECT range_agg(daterange(first_day,source_end)) AS present,
                range_agg(daterange(first_day,import_end)) FILTER (WHERE import_end IS NOT NULL) AS importable,
                range_agg(daterange(first_day,duplicate_end)) FILTER (WHERE duplicate_end IS NOT NULL) AS duplicates,
                range_agg(daterange(first_day,excluded_end)) FILTER (WHERE excluded_end IS NOT NULL) AS exclusions
            FROM local_ranges
        ), extent AS (
            SELECT *, range_merge(present) AS bounds FROM coverage WHERE present IS NOT NULL
        ), gaps AS (
            SELECT lower(r) AS first_day, upper(r)-1 AS last_day, upper(r)-lower(r) AS days
            FROM extent CROSS JOIN LATERAL unnest(datemultirange(bounds) - present) AS r
        ), years AS (
            SELECT y AS year, datemultirange(daterange(make_date(y,1,1),make_date(y+1,1,1))) AS period
            FROM extent CROSS JOIN LATERAL generate_series(extract(year FROM lower(bounds))::int,
                extract(year FROM upper(bounds)-1)::int) AS y
            ORDER BY y DESC LIMIT 60
        ), annual AS (
            SELECT y.year,
                coalesce((SELECT sum(upper(r)-lower(r)) FROM unnest(e.present * y.period) AS r),0) AS recorded,
                coalesce((SELECT sum(upper(r)-lower(r)) FROM unnest(e.importable * y.period) AS r),0) AS importable,
                coalesce((SELECT sum(upper(r)-lower(r)) FROM unnest(e.duplicates * y.period) AS r),0) AS duplicates,
                coalesce((SELECT sum(upper(r)-lower(r)) FROM unnest(e.exclusions * y.period) AS r),0) AS exclusions
            FROM years y CROSS JOIN extent e
        )
        """;

    internal const string Projection = """
        (SELECT jsonb_build_object(
            'recordedDays', (SELECT sum(upper(r)-lower(r)) FROM unnest(e.present) AS r),
            'totalDays', upper(e.bounds)-lower(e.bounds),
            'yearCount', extract(year FROM upper(e.bounds)-1)::int-extract(year FROM lower(e.bounds))::int+1,
            'gapCount', (SELECT count(*) FROM gaps),
            'gaps', coalesce((SELECT jsonb_agg(jsonb_build_object('from',first_day,'to',last_day,'days',days)
                ORDER BY first_day) FROM (SELECT * FROM gaps ORDER BY days DESC,first_day LIMIT 20) selected),'[]'::jsonb),
            'years', (SELECT jsonb_agg(jsonb_build_object('year',year,'recordedDays',recorded,'importableDays',importable,
                'duplicateDays',duplicates,'excludedDays',exclusions) ORDER BY year DESC) FROM annual)
        )::text FROM extent e)
        """;
}
