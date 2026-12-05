namespace Life;

internal sealed record GoogleTimelineVariant(bool Stored, string? PlaceName, string? Category,
    double? Latitude, double? Longitude, double? EndLatitude, double? EndLongitude,
    double? DistanceMeters, int? RoutePoints);

internal sealed record GoogleTimelineConflict(string Kind, long StartMs, long EndMs, GoogleTimelineVariant Incoming,
    IReadOnlyList<GoogleTimelineVariant> Alternatives, bool MoreAlternatives);

internal static class GoogleTimelineConflicts
{
    const string Fields = """
        'stored',v.stored,'placeName',left(v.place_name,160),'category',left(v.category,80),
        'latitude',v.latitude,'longitude',v.longitude,'endLatitude',v.end_latitude,'endLongitude',v.end_longitude,
        'distanceMeters',v.distance_meters,'routePoints',CASE WHEN jsonb_typeof(v.route_evidence->'waypoints')='array'
            THEN jsonb_array_length(v.route_evidence->'waypoints') END
        """;

    // Cap the comparison per response and per record. The inventory still carries the full conflict count.
    internal const string Projection = $"""
        coalesce((SELECT jsonb_agg(sample ORDER BY s.start_ms,s.kind,s.id)
            FROM (SELECT * FROM classified WHERE conflict AND NOT (duplicate OR excluded)
                ORDER BY start_ms,kind,id LIMIT 12) s
            CROSS JOIN LATERAL (
                SELECT coalesce(jsonb_agg(jsonb_build_object({Fields}) ORDER BY v.stored DESC,v.id)
                    FILTER (WHERE rank <= 3),'[]'::jsonb) AS variants, count(*) > 3 AS more
                FROM (
                    SELECT *,row_number() OVER (ORDER BY stored DESC,id) AS rank
                    FROM (
                        (SELECT r.id,true AS stored,r.place_name,r.category,r.latitude,r.longitude,
                            r.end_latitude,r.end_longitude,r.distance_meters,e.route_evidence
                        FROM {GoogleTimelineImport.Table} r LEFT JOIN google_timeline_evidence e ON e.record_id=r.id
                        WHERE r.kind=s.kind AND r.start_ms=s.start_ms AND r.end_ms=s.end_ms AND r.id<>s.id
                        ORDER BY r.id LIMIT 4)
                        UNION ALL
                        (SELECT r.id,false,r.place_name,r.category,r.latitude,r.longitude,
                            r.end_latitude,r.end_longitude,r.distance_meters,r.route_evidence
                        FROM google_timeline_stage r WHERE r.kind IN ('visit','trip') AND r.kind=s.kind
                            AND r.start_ms=s.start_ms AND r.end_ms=s.end_ms AND r.id<>s.id
                            AND NOT EXISTS (SELECT FROM {GoogleTimelineErasure.Table} e WHERE e.id=r.id)
                            AND NOT EXISTS (SELECT FROM {GoogleTimelineImport.Table} saved WHERE saved.id=r.id)
                        ORDER BY r.id LIMIT 4)
                    ) matching
                ) v
            ) alternatives
            CROSS JOIN LATERAL (
                SELECT jsonb_build_object('kind',s.kind,'startMs',s.start_ms,'endMs',s.end_ms,
                    'incoming',jsonb_build_object({Fields}),'alternatives',alternatives.variants,
                    'moreAlternatives',alternatives.more) AS sample
                FROM (SELECT s.*,false AS stored) v
            ) preview
        ),'[]'::jsonb)::text
        """;
}
