import labels from "./locales/nl.json";
import { useRef, useState } from "react";
import {
  api,
  localDate,
  listSeries,
  type SeriesDescriptor,
  type EntryType,
  seriesPath,
  readMeasurementPage,
} from "./data";
import { coveragePath } from "./SourceCoverage";
import { JournalFinder } from "./JournalFinder";
import {
  PeriodFields,
  periodPath,
  previousPeriods,
  validPeriods,
} from "./PeriodComparison";
const reports: Record<string, string> = {
  list_metrics: labels.metricCatalog,
  get_coverage: labels.datasetCoverage,
  get_series: labels.singleDayPoints,
  search_events: labels.searchJournal,
  compare_periods: labels.comparePeriods,
  compute_correlation: labels.laggedCorrelation,
  detect_anomalies: labels.anomalyReport,
  analyze_experiment: labels.experimentResults,
  summarize_period: labels.periodSummary,
};
export function ReportShare({
  sources,
  types,
  today,
}: {
  sources: { id: string; label: string }[];
  types: EntryType[];
  today: string;
}) {
  const [coverageSource, setCoverageSource] = useState("");
  const [clients, setClients] = useState<string[]>([]),
    [client, setClient] = useState("");
  const [kind, setKind] = useState("compare_periods"),
    [day, setDay] = useState(localDate()),
    [days, setDays] = useState(30),
    [x, setX] = useState("sleep"),
    [y, setY] = useState("hrv"),
    [lag, setLag] = useState(0);
  const [series, setSeries] = useState<SeriesDescriptor[]>([]),
    [index, setIndex] = useState(0);
  const [dates, setDates] = useState(() =>
    previousPeriods(localDate(), "month"),
  );
  const [compareCaffeine, setCompareCaffeine] = useState(false);
  const isPeriodReport =
    kind === "get_coverage" ||
    kind === "summarize_period" ||
    (kind === "compare_periods" && !compareCaffeine);
  const revision = useRef(0);
  const [pointPage, setPointPage] = useState<{
    cursors: (string | null)[];
    next: string | null;
  } | null>(null);
  const [result, setResult] = useState<{
      tool: string;
      selection: string;
      page?: number;
      result: unknown;
    } | null>(null),
    [grant, setGrant] = useState(""),
    [error, setError] = useState("");
  const reset = () => {
    revision.current++;
    setPointPage(null);
    setResult(null);
    setGrant("");
    setError("");
  };
  const [studies, setStudies] = useState<
    { id: string; name: string; version: number }[]
  >([]);
  const [studyId, setStudyId] = useState("");
  async function preview(cursors: (string | null)[] = [null]) {
    reset();
    const current = revision.current;
    try {
      setError("");
      const selected = series[index];
      const query: Record<string, string> = {
        list_metrics: "/metrics",
        get_coverage: coverageSource
          ? coveragePath(coverageSource, dates.from, dates.to)
          : "",
        get_series: selected ? seriesPath(selected, day) : "",
        compare_periods: compareCaffeine
          ? "/analyses/compare?end=" + day + "&days=" + days
          : periodPath(dates, true),
        compute_correlation:
          "/analyses/correlation?end=" +
          day +
          "&days=" +
          days +
          "&x=" +
          x +
          "&y=" +
          y +
          "&lag=" +
          lag,
        detect_anomalies:
          "/analyses/anomalies?end=" + day + "&days=" + days + "&metric=" + x,
        analyze_experiment: studyId
          ? "/experiments/" +
            studyId +
            "/report?version=" +
            studies.find((s) => s.id === studyId)?.version
          : "",
        summarize_period: periodPath(dates, false),
      };
      if (!query[kind]) throw new Error(labels.selectAvailableSeries);
      let data: unknown;
      if (kind === "get_series") {
        const page = await readMeasurementPage(
          selected,
          day,
          cursors[cursors.length - 1],
        );
        if (current !== revision.current) return;
        setPointPage({ cursors, next: page.nextCursor });
        data = page.points;
      } else {
        data = await api(query[kind]);
      }
      if (kind === "analyze_experiment") {
        const {
          id,
          version,
          unit,
          baseline,
          intervention,
          difference,
          sensitivity,
          uncertainty,
          method,
        } = data as Record<string, unknown>;
        data = {
          id,
          version,
          unit,
          baseline,
          intervention,
          difference,
          sensitivity,
          uncertainty,
          method,
        };
      }
      if (current === revision.current)
        setResult({
          tool: kind,
          selection: query[kind],
          ...(kind === "get_series" && { page: cursors.length }),
          result: data,
        });
    } catch (e) {
      if (current === revision.current) setError((e as Error).message);
    }
  }
  const metric = (v: string, set: (v: string) => void) => (
    <select
      value={v}
      onChange={(e) => {
        reset();
        set(e.target.value);
      }}
    >
      {Object.entries({
        sleep: labels.sleepDuration,
        hrv: labels.nightHrv,
        rest: labels.restingHeartRate,
        score: labels.sleepScore,
      }).map(([v, n]) => (
        <option key={v} value={v}>
          {n}
        </option>
      ))}
    </select>
  );
  return (
    <section className="panel" aria-labelledby="share-report-title">
      <h2 id="share-report-title">{labels.shareAnalysis}</h2>
      <details
        onToggle={async (e) => {
          if (e.currentTarget.open)
            try {
              setClients(await api<string[]>("/mcp/clients"));
            } catch (err) {
              setError((err as Error).message);
            }
        }}
      >
        <summary>{labels.selectReport}</summary>
        {clients.length > 0 && (
          <label>
            {labels.reportRecipient}
            <select
              aria-label={labels.reportRecipient}
              value={client}
              onChange={(e) => {
                reset();
                setClient(e.target.value);
              }}
            >
              <option value="">{labels.localStdioClient}</option>
              {clients.map((id) => (
                <option key={id} value={id}>
                  {id}
                </option>
              ))}
            </select>
          </label>
        )}
        <label>
          {labels.analysis}
          <select
            aria-label={labels.analysis}
            value={kind}
            onChange={async (e) => {
              reset();
              setKind(e.target.value);
              if (e.target.value === "analyze_experiment") {
                setStudyId("");
                try {
                  setStudies(await api("/experiments"));
                } catch (err) {
                  setError((err as Error).message);
                }
              }
              if (e.target.value === "get_series")
                try {
                  setSeries(await listSeries());
                } catch (err) {
                  setError((err as Error).message);
                }
            }}
          >
            {Object.entries(reports).map(([k, v]) => (
              <option value={k} key={k}>
                {v}
              </option>
            ))}
          </select>
        </label>
        {kind === "get_coverage" && (
          <label>
            {labels.coverageSource}
            <select
              value={coverageSource}
              onChange={(e) => {
                reset();
                setCoverageSource(e.target.value);
              }}
            >
              <option value="">{labels.choose}</option>
              {sources.map((s) => (
                <option key={s.id} value={s.id}>
                  {s.label}
                </option>
              ))}
            </select>
          </label>
        )}
        {kind === "analyze_experiment" && (
          <label>
            {labels.selectExperiment}
            <select
              value={studyId}
              onChange={(e) => {
                reset();
                setStudyId(e.target.value);
              }}
            >
              <option value="">{labels.choose}</option>
              {studies.map((s) => (
                <option key={s.id} value={s.id}>
                  {s.name} · v{s.version}
                </option>
              ))}
            </select>
          </label>
        )}
        {kind === "compare_periods" && (
          <label>
            {labels.comparisonType}
            <select
              value={compareCaffeine ? "caffeine" : "dates"}
              onChange={(e) => {
                reset();
                setCompareCaffeine(e.target.value === "caffeine");
              }}
            >
              <option value="dates">{labels.comparePeriods}</option>
              <option value="caffeine">{labels.caffeineAndSleep}</option>
            </select>
          </label>
        )}
        {kind === "search_events" ? (
          <JournalFinder
            day={today}
            types={types}
            onPreview={(preview) => {
              reset();
              setResult(preview);
            }}
          />
        ) : isPeriodReport ? (
          <PeriodFields
            day={localDate()}
            dates={dates}
            comparison={kind === "compare_periods"}
            change={(d) => {
              reset();
              setDates(d);
            }}
          />
        ) : (
          <div className="pair">
            <label>
              {labels.date}
              <input
                type="date"
                value={day}
                onChange={(e) => {
                  reset();
                  setDay(e.target.value);
                }}
              />
            </label>
            <label>
              {labels.period}
              <select
                value={days}
                onChange={(e) => {
                  reset();
                  setDays(+e.target.value);
                }}
              >
                <option value="7">{labels.sevenDays}</option>
                <option value="30">{labels.thirtyDays}</option>
                <option value="365">{labels.yearDays}</option>
              </select>
            </label>
          </div>
        )}
        {kind === "get_series" && (
          <label>
            {labels.series}
            <select
              value={index}
              onChange={(e) => {
                reset();
                setIndex(+e.target.value);
              }}
            >
              {series.map((s, i) => (
                <option key={i} value={i}>
                  {s.label} · {s.metric} {s.unit || labels.noUnitSpecified} ·{" "}
                  {s.dataset}
                </option>
              ))}
            </select>
          </label>
        )}
        {["detect_anomalies", "compute_correlation"].includes(kind) && (
          <label>
            {labels.metric}
            {metric(x, setX)}
          </label>
        )}
        {kind === "compute_correlation" && (
          <>
            <label>
              {labels.nextMetric}
              {metric(y, setY)}
            </label>
            <label>
              {labels.lagDays}
              <input
                type="number"
                min="0"
                max="7"
                value={lag}
                onChange={(e) => {
                  reset();
                  setLag(+e.target.value);
                }}
              />
            </label>
          </>
        )}
        {kind !== "search_events" && (
          <button
            disabled={
              (isPeriodReport &&
                !validPeriods(dates, kind === "compare_periods")) ||
              (kind === "get_coverage" &&
                !sources.some((s) => s.id === coverageSource))
            }
            onClick={() => void preview()}
          >
            {labels.calculatePreview}
          </button>
        )}
        {pointPage && (
          <div className="actions">
            {pointPage.cursors.length > 1 && (
              <button
                onClick={() => void preview(pointPage.cursors.slice(0, -1))}
              >
                {labels.previousMeasurements}
              </button>
            )}
            {pointPage.next && (
              <button
                onClick={() =>
                  void preview([...pointPage.cursors, pointPage.next])
                }
              >
                {labels.nextMeasurements}
              </button>
            )}
          </div>
        )}
        {result != null && (
          <>
            <pre
              className="report-preview"
              tabIndex={0}
              aria-label={labels.reportPreview}
            >
              {JSON.stringify(result, null, 2)}
            </pre>
            <button
              disabled={!!grant}
              onClick={async () => {
                const current = revision.current;
                try {
                  const issued = await api<{ grant: string }>(
                    "/shares",
                    "POST",
                    {
                      tool: result.tool,
                      result,
                      client: client || null,
                    },
                  );
                  if (current === revision.current) setGrant(issued.grant);
                } catch (e) {
                  if (current === revision.current)
                    setError((e as Error).message);
                }
              }}
            >
              {labels.grantOnce}
            </button>
          </>
        )}
        {grant && (
          <label>
            {labels.mcpCode}
            <input readOnly value={grant} onFocus={(e) => e.target.select()} />
          </label>
        )}
        <button
          onClick={async () => {
            try {
              await api("/shares/revoke", "POST");
              reset();
              setError(labels.grantsRevoked);
            } catch (e) {
              setError((e as Error).message);
            }
          }}
        >
          {labels.revokeAll}
        </button>
        {error && <p role="status">{error}</p>}
      </details>
    </section>
  );
}
