import { useEffect, useState } from "react";
import {
  api,
  dayShift,
  localDate,
  ownerApi,
  requireData,
  seriesKey,
  seriesLabel,
  type EntryType,
  type SeriesDescriptor,
  type SeriesIdentity,
} from "./data";
import labels from "./locales/nl.json";
import { journalAxisKey, journalAxisOptions, type JournalAxis } from "./journalAxes";

type OutcomeSelection = { outcome: string; series?: SeriesIdentity | null; journal?: JournalAxis | null };
type JournalOptions = ReturnType<typeof journalAxisOptions>;
type Protocol = OutcomeSelection & {
  name: string;
  baselineStart: string;
  changeStart: string;
  endDay: string;
  exposure: string;
  schedule: string;
  repeats: number;
  washoutDays: number;
  randomize: boolean;
  reason: string;
  secondaryOutcomes?: OutcomeSelection[] | null;
};
type Phase = { arm: string; start: string; end: string };
type Point = {
  day: string;
  arm: string;
  value: number | null;
  conflicting?: boolean;
  washout: boolean;
  adherence: string;
  illness: boolean;
  travel: boolean;
  note: string;
  revision: number;
};
type Summary = {
  planned: number;
  future: number;
  available: number;
  missing: number;
  washout: number;
  adherent: number;
  reported: number;
  mean: number | null;
};
type Contrast = { baseline: Summary; intervention: Summary; difference: number | null };
type CyclePolicy = "all" | "checkIns" | "journal";
type CycleSummary = { comparable: number; difference: number | null; minimum: number | null; maximum: number | null };
type CycleReport = {
  minimumDaysPerPhase: number;
  minimumCycles: number;
  all: CycleSummary;
  checkIns: CycleSummary;
  journal: CycleSummary | null;
  cycles: {
    number: number;
    status: "scheduled" | "ongoing" | "complete";
    first: Phase;
    second: Phase;
    all: Contrast;
    checkIns: Contrast;
    journal: Contrast | null;
  }[];
};
type Report = {
  id: string;
  version: number;
  definition: Protocol;
  phases: Phase[];
  points: Point[];
  baseline: Summary;
  intervention: Summary;
  unit: string;
  differenceUnit: string;
  sourceLabels?: Record<string, string>;
  outcomeIndex?: number;
  difference: number | null;
  uncertainty: number[] | null;
  sensitivity: Contrast;
  cycleComparison?: CycleReport | null;
  journalSensitivity?: {
    days: Record<string, { illness: boolean; vacation: boolean }>;
    baseline: Summary;
    intervention: Summary;
    difference: number | null;
  } | null;
};

function ExperimentCycles({ comparison, display, displayDifference }: {
  comparison: CycleReport;
  display: (value: number | null) => string;
  displayDifference: (value: number | null) => string;
}) {
  const [policy, setPolicy] = useState<CyclePolicy>("all");
  const summary = comparison[policy] ?? comparison.all;
  function phaseDetails(phase: Phase, counts: Summary, unfiltered: Summary) {
    const excluded = unfiltered.available + unfiltered.missing - counts.available - counts.missing;
    return (
      <>
        <strong>{display(counts.mean)}</strong>
        <div>{phase.start} – {phase.end}</div>
        <small>{counts.available} {labels.measurementsLower} · {counts.missing} {labels.missingDays}</small>
        {counts.washout > 0 && <div><small>{counts.washout} {labels.studyCycleWashoutDays}</small></div>}
        {excluded > 0 && <div><small>{excluded} {labels.studyCycleExcludedDays}</small></div>}
      </>
    );
  }
  return (
    <details>
      <summary>{labels.studyCycleComparison}</summary>
      <p>{labels.studyCycleMethod
        .replace("{days}", String(comparison.minimumDaysPerPhase))
        .replace("{cycles}", String(comparison.minimumCycles))}</p>
      <label>
        {labels.studyCycleFilter}
        <select value={policy} onChange={(event) => setPolicy(event.target.value as CyclePolicy)}>
          <option value="all">{labels.studyCycleAll}</option>
          <option value="checkIns">{labels.studyCycleCheckIns}</option>
          {comparison.journal && <option value="journal">{labels.studyCycleJournal}</option>}
        </select>
      </label>
      <p>{labels.studyCycleAverage} · <strong>{summary.difference == null ? labels.notEstimable : displayDifference(summary.difference)}</strong></p>
      <p>
        {labels.studyComparableCycles.replace("{available}", String(summary.comparable)).replace("{planned}", String(comparison.cycles.length))}
        {summary.minimum != null && summary.maximum != null && (
          <> · {labels.studyCycleSpread.replace("{min}", displayDifference(summary.minimum)).replace("{max}", displayDifference(summary.maximum))}</>
        )}
      </p>
      <div className="experiment-cycle-table" role="region" aria-label={labels.studyCycleComparison} tabIndex={0}>
        <table className="analysis-table">
          <thead><tr>
            <th scope="col">{labels.studyCycleColumn}</th>
            <th scope="col">{labels.baselineArm}</th>
            <th scope="col">{labels.interventionArm}</th>
            <th scope="col">{labels.studyCycleDifference}</th>
          </tr></thead>
          <tbody>{comparison.cycles.map((cycle) => {
            const result = cycle[policy] ?? cycle.all;
            const baseline = cycle.first.arm === "A" ? cycle.first : cycle.second;
            const intervention = cycle.first.arm === "B" ? cycle.first : cycle.second;
            return (
              <tr key={cycle.number}>
                <th scope="row">{cycle.number} · {cycle.first.arm} → {cycle.second.arm}</th>
                <td>{phaseDetails(baseline, result.baseline, cycle.all.baseline)}</td>
                <td>{phaseDetails(intervention, result.intervention, cycle.all.intervention)}</td>
                <td>{cycle.status === "scheduled" ? labels.studyCycleScheduled
                  : cycle.status === "ongoing" ? labels.studyCycleOngoing
                  : result.difference == null ? labels.notEstimable : displayDifference(result.difference)}</td>
              </tr>
            );
          })}</tbody>
        </table>
      </div>
    </details>
  );
}
type Study = { id: string; name: string; version: number };
const outcomes: Record<string, string> = {
  sleep: labels.sleepDuration,
  hrv: labels.nightHrv,
  rest: labels.restingHeartRate,
  score: labels.sleepScore,
  ...labels.studyJournalRatings,
  "headache-days": labels.studyHeadacheDays,
  series: labels.studySeriesOutcome,
  journal: labels.studyJournalOutcome,
};
function outcomeNote(outcome: string) {
  if (outcome === "series") return labels.studyDailyMedian;
  if (outcome === "journal") return labels.correlationJournalMethod;
  if (outcome === "headache-days") return labels.studyHeadacheMethod;
  if (Object.hasOwn(labels.studyJournalRatings, outcome))
    return labels.studyRatingMethod;
}
function displayOutcome(choice: OutcomeSelection, journalOptions: JournalOptions, sourceLabels?: Record<string, string>) {
  const { series, journal } = choice;
  if (series) return seriesLabel({ ...series, label: sourceLabels?.[series.source] ?? series.source });
  if (journal) return journalOptions.find(option => option.key === journalAxisKey(journal))?.label
    ?? [outcomes.journal, journal.type, journal.field, "v" + journal.version].join(" · ");
  return outcomes[choice.outcome];
}

function OutcomePicker({ value, peers, catalog, journalOptions, name, measurementName, journalName, onChange }: {
  value: OutcomeSelection;
  peers: OutcomeSelection[];
  catalog: SeriesDescriptor[] | undefined;
  journalOptions: JournalOptions;
  name: string;
  measurementName: string;
  journalName: string;
  onChange: (choice: OutcomeSelection) => void;
}) {
  const selectedSeries = value.series;
  const selectedJournal = value.journal ? journalAxisKey(value.journal) : "";
  return (
    <>
      <label>
        {name}
        <select required value={value.outcome} onChange={(event) => onChange({ outcome: event.target.value, series: null, journal: null })}>
          <option value="" disabled>{labels.studyChooseOutcome}</option>
          {Object.entries(outcomes).map(([outcome, label]) => (
            <option key={outcome} value={outcome} disabled={outcome !== "series" && outcome !== "journal" && peers.some(peer => peer.outcome === outcome)}>
              {label}
            </option>
          ))}
        </select>
      </label>
      {value.outcome === "series" && (
        <label>
          {measurementName}
          <select required value={selectedSeries ? seriesKey(selectedSeries) : ""} onChange={(event) => {
            const row = catalog?.find(series => seriesKey(series) === event.target.value);
            onChange({ outcome: "series", journal: null, series: row ? { source: row.source, dataset: row.dataset, metric: row.metric, unit: row.unit } : null });
          }}>
            <option value="">{labels.selectAvailableSeries}</option>
            {selectedSeries && !catalog?.some(series => seriesKey(series) === seriesKey(selectedSeries)) && (
              <option value={seriesKey(selectedSeries)}>{displayOutcome(value, journalOptions)}</option>
            )}
            {catalog?.map(series => (
              <option key={seriesKey(series)} value={seriesKey(series)}
                disabled={peers.some(peer => peer.series && seriesKey(peer.series) === seriesKey(series))}>
                {seriesLabel(series)}
              </option>
            ))}
          </select>
        </label>
      )}
      {value.outcome === "journal" && (
        <label>
          {journalName}
          <select required value={selectedJournal} onChange={(event) => {
            const option = journalOptions.find(row => row.key === event.target.value);
            onChange({ outcome: "journal", series: null, journal: option?.request.journal ?? null });
          }}>
            <option value="">{labels.studyChooseJournalField}</option>
            {selectedJournal && !journalOptions.some(option => option.key === selectedJournal) && (
              <option value={selectedJournal}>{displayOutcome(value, journalOptions)}</option>
            )}
            {journalOptions.map(option => (
              <option key={option.key} value={option.key}
                disabled={peers.some(peer => peer.journal && journalAxisKey(peer.journal) === option.key)}>
                {option.label}
              </option>
            ))}
          </select>
        </label>
      )}
      {outcomeNote(value.outcome) && <small>{outcomeNote(value.outcome)}</small>}
    </>
  );
}

function defaults(): Protocol {
  const day = localDate();
  return {
    name: "",
    outcome: "sleep",
    exposure: "",
    schedule: "",
    baselineStart: day,
    changeStart: dayShift(day, 7),
    endDay: dayShift(day, 13),
    repeats: 1,
    washoutDays: 0,
    randomize: false,
    reason: "",
  };
}
function ProtocolForm({
  initial,
  types,
  editing,
  onSave,
  onCancel,
}: {
  initial: Protocol;
  types: EntryType[];
  editing: boolean;
  onSave: (p: Protocol) => Promise<void>;
  onCancel: () => void;
}) {
  const [p, set] = useState({ ...initial, reason: "" }),
    [busy, setBusy] = useState(false),
    [error, setError] = useState("");
  const [catalog, setCatalog] = useState<SeriesDescriptor[]>();
  const [catalogError, setCatalogError] = useState("");
  const secondary = p.secondaryOutcomes ?? [];
  const journalOptions = journalAxisOptions(types, [p, ...secondary].flatMap(choice => choice.journal ? [choice.journal] : []));
  const needsCatalog = p.outcome === "series" || secondary.some(choice => choice.outcome === "series");
  useEffect(() => {
    if (!needsCatalog) return;
    const request = new AbortController();
    setCatalogError("");
    ownerApi
      .GET("/api/v1/series", {
        params: { query: { numericOnly: true } },
        signal: request.signal,
      })
      .then(requireData)
      .then((rows) => {
        if (!request.signal.aborted) setCatalog(rows);
      })
      .catch((e) => {
        if (!request.signal.aborted) setCatalogError(e.message);
      });
    return () => request.abort();
  }, [needsCatalog]);
  function field<K extends keyof Protocol>(key: K, value: Protocol[K]) {
    set((previous) => ({ ...previous, [key]: value }));
  }
  return (
    <form
      onSubmit={async (e) => {
        e.preventDefault();
        setBusy(true);
        setError("");
        try {
          await onSave(p);
        } catch (e) {
          setError((e as Error).message);
        } finally {
          setBusy(false);
        }
      }}
    >
      <label>
        {labels.hypothesis}
        <input
          required
          maxLength={160}
          value={p.name}
          onChange={(e) => field("name", e.target.value)}
        />
      </label>
      <OutcomePicker value={p} peers={secondary} catalog={catalog} journalOptions={journalOptions} name={labels.primaryOutcome}
        measurementName={labels.studyMeasurementSeries} journalName={labels.studyJournalField}
        onChange={choice => set(previous => ({ ...previous, ...choice }))} />
      {secondary.length > 0 && <p>{labels.studySecondaryHint}</p>}
      {secondary.map((choice, index) => (
        <div key={index}>
          <OutcomePicker value={choice} peers={[p, ...secondary.filter((_, position) => position !== index)]} catalog={catalog} journalOptions={journalOptions}
            name={labels.studySecondaryOutcome.replace("{number}", String(index + 1))}
            measurementName={labels.studySecondarySeries.replace("{number}", String(index + 1))}
            journalName={labels.studySecondaryJournalField.replace("{number}", String(index + 1))}
            onChange={value => field("secondaryOutcomes", secondary.map((item, position) => position === index ? value : item))} />
          <button type="button" onClick={() => field("secondaryOutcomes", secondary.filter((_, position) => position !== index))}>
            {labels.studyRemoveSecondary.replace("{number}", String(index + 1))}
          </button>
        </div>
      ))}
      {secondary.length < 3 && (
        <button type="button" onClick={() => field("secondaryOutcomes", [...secondary, { outcome: "" }])}>
          {labels.studyAddSecondary}
        </button>
      )}
      {needsCatalog && catalogError && <p role="alert">{catalogError}</p>}
      {needsCatalog && !catalogError && catalog?.length === 0 && <p>{labels.noSeries}</p>}
      <label>
        {labels.exposureRule}
        <input
          required
          maxLength={500}
          value={p.exposure}
          onChange={(e) => field("exposure", e.target.value)}
        />
      </label>
      <label>
        {labels.measurementSchedule}
        <input
          required
          maxLength={500}
          value={p.schedule}
          onChange={(e) => field("schedule", e.target.value)}
        />
      </label>
      <div className="pair">
        <label>
          {labels.baselineStart}
          <input
            required
            type="date"
            value={p.baselineStart}
            onChange={(e) => field("baselineStart", e.target.value)}
          />
        </label>
        <label>
          {labels.interventionStart}
          <input
            required
            type="date"
            min={dayShift(p.baselineStart || localDate(), 1)}
            value={p.changeStart}
            onChange={(e) => field("changeStart", e.target.value)}
          />
        </label>
      </div>
      <label>
        {labels.endFirstCycle}
        <input
          required
          type="date"
          value={p.endDay}
          min={p.changeStart}
          onChange={(e) => field("endDay", e.target.value)}
        />
      </label>
      <div className="pair">
        <label>
          {labels.cycles}
          <input
            type="number"
            min={1}
            max={12}
            value={p.repeats}
            onChange={(e) => field("repeats", +e.target.value)}
          />
        </label>
        <label>
          {labels.washoutLength}
          <input
            type="number"
            min={0}
            value={p.washoutDays}
            onChange={(e) => field("washoutDays", +e.target.value)}
          />
        </label>
      </div>
      <label className="check">
        <input
          type="checkbox"
          checked={p.randomize}
          onChange={(e) => field("randomize", e.target.checked)}
        />
        {labels.randomizedOrder}
      </label>
      {editing && (
        <label>
          {labels.changeReason}
          <input
            required
            maxLength={500}
            value={p.reason}
            onChange={(e) => field("reason", e.target.value)}
          />
        </label>
      )}
      {error && <p role="alert">{error}</p>}
      <div className="actions">
        <button type="submit" className="primary" disabled={busy}>
          {labels.saveExperiment}
        </button>
        <button type="button" disabled={busy} onClick={onCancel}>
          {labels.close}
        </button>
      </div>
    </form>
  );
}
function CheckIn({
  report,
  point,
  reload,
}: {
  report: Report;
  point: Point;
  reload: () => void;
}) {
  const [draft, set] = useState(point),
    [error, setError] = useState(""),
    [busy, setBusy] = useState(false);
  return (
    <form
      onSubmit={async (e) => {
        e.preventDefault();
        setBusy(true);
        try {
          await api("/experiments/" + report.id + "/days/" + point.day, "PUT", {
            ...draft,
            version: report.version,
          });
          reload();
        } catch (e) {
          setError((e as Error).message);
        } finally {
          setBusy(false);
        }
      }}
    >
      <label>
        {labels.adherence}
        <select
          value={draft.adherence}
          onChange={(e) => set({ ...draft, adherence: e.target.value })}
        >
          <option value="unknown">{labels.unknown}</option>
          <option value="met">{labels.protocolMet}</option>
          <option value="missed">{labels.protocolMissed}</option>
        </select>
      </label>
      <div className="pair">
        <label className="check">
          <input
            type="checkbox"
            checked={draft.illness}
            onChange={(e) => set({ ...draft, illness: e.target.checked })}
          />
          {labels.illnessDay}
        </label>
        <label className="check">
          <input
            type="checkbox"
            checked={draft.travel}
            onChange={(e) => set({ ...draft, travel: e.target.checked })}
          />
          {labels.travelDay}
        </label>
      </div>
      <label>
        {labels.deviations}
        <input
          maxLength={1000}
          value={draft.note}
          onChange={(e) => set({ ...draft, note: e.target.value })}
        />
      </label>
      <button disabled={busy}>{labels.saveCheckIn}</button>
      {error && <p role="alert">{error}</p>}
    </form>
  );
}

export function ExperimentPanel({ types }: { types: EntryType[] }) {
  const [studies, setStudies] = useState<Study[]>([]),
    [id, setId] = useState(""),
    [version, setVersion] = useState(0),
    [selectedOutcome, setSelectedOutcome] = useState(0),
    [loaded, setLoaded] = useState<{ report: Report; stamp: number } | null>(null);
  const [editing, setEditing] = useState<"new" | "revise" | null>(null),
    [stamp, setStamp] = useState(0),
    [error, setError] = useState(""),
    [day, setDay] = useState(localDate());
  const reload = () => setStamp((v) => v + 1);
  useEffect(() => {
    let active = true;
    api<Study[]>("/experiments")
      .then((r) => {
        if (active) setStudies(r);
      })
      .catch((e) => {
        if (active) setError(e.message);
      });
    return () => {
      active = false;
    };
  }, [stamp]);
  useEffect(() => {
    let active = true;
    setError("");
    if (id && version)
      api<Report>(
        "/experiments/" +
          id +
          "/report?version=" +
          version +
          "&includeJournalPeriods=true" +
          (selectedOutcome > 0 ? "&secondary=" + selectedOutcome : ""),
      )
        .then((r) => {
          if (active) {
            setLoaded({ report: r, stamp });
            setDay((old) =>
              old < r.phases[0].start
                ? r.phases[0].start
                : old > r.phases.at(-1)!.end
                  ? r.phases.at(-1)!.end
                  : old,
            );
          }
        })
        .catch((e) => {
          if (active) setError(e.message);
        });
    return () => {
      active = false;
    };
  }, [id, version, selectedOutcome, stamp]);
  const saved = loaded?.report;
  const matching = saved?.id === id && saved.version === version ? saved : undefined;
  const report = matching && loaded?.stamp === stamp && (matching.outcomeIndex ?? 0) === selectedOutcome ? matching : undefined;
  const choices = matching ? [matching.definition, ...(matching.definition.secondaryOutcomes ?? [])] : [];
  const journalOptions = journalAxisOptions(types, choices.flatMap(choice => choice.journal ? [choice.journal] : []));
  const shownOutcome = report ? choices[selectedOutcome] : undefined;
  const latest = studies.find((s) => s.id === id)?.version ?? 0;
  const point = report?.points.find((p) => p.day === day);
  function display(v: number | null, unit = report?.unit) {
    if (v == null) return "—";
    let suffix = unit;
    if (!shownOutcome?.series) {
      if (unit === "percentage-points") suffix = labels.percentagePoints;
      if (unit === "score") suffix = labels.scoreUnit;
    }
    const number = v.toLocaleString("nl-NL", { maximumFractionDigits: 2 });
    return suffix ? number + " " + suffix : number;
  }
  const displayDifference = (v: number | null) =>
    display(v, report?.differenceUnit);
  function displayPoint(p: Point) {
    if (shownOutcome?.outcome === "headache-days") {
      if (p.conflicting) return labels.studyHeadacheConflict;
      if (p.value === 100) return labels.headache;
      if (p.value === 0) return labels.studyHeadacheAbsent;
    }
    return display(p.value);
  }
  return (
    <section className="panel">
      <div className="section-head">
        <h2>{labels.personalExperiments}</h2>
        <button onClick={() => setEditing("new")}>
          {labels.newExperiment}
        </button>
      </div>
      {error && <p role="alert">{error}</p>}
      {editing ? (
        <ProtocolForm
          key={editing + id + version}
          types={types}
          initial={
            editing === "revise" && report ? report.definition : defaults()
          }
          editing={editing === "revise"}
          onCancel={() => setEditing(null)}
          onSave={async (p) => {
            const saved = await api<{ id: string; version: number }>(
              editing === "revise"
                ? "/experiments/" + id + "/protocol?version=" + version
                : "/experiments",
              editing === "revise" ? "PUT" : "POST",
              p,
            );
            setEditing(null);
            setId(saved.id);
            setVersion(saved.version);
            setSelectedOutcome(0);
            reload();
          }}
        />
      ) : (
        <>
          {studies.length > 0 && (
            <label>
              {labels.selectExperiment}
              <select
                value={id}
                onChange={(e) => {
                  setId(e.target.value);
                  setSelectedOutcome(0);
                  setVersion(
                    studies.find((s) => s.id === e.target.value)?.version ?? 0,
                  );
                }}
              >
                <option value="">{labels.choose}</option>
                {studies.map((s) => (
                  <option key={s.id} value={s.id}>
                    {s.name}
                  </option>
                ))}
              </select>
            </label>
          )}
          {id && latest > 0 && (
            <label>
              {labels.protocolVersion}
              <select
                value={version}
                onChange={(e) => {
                  setVersion(+e.target.value);
                  setSelectedOutcome(0);
                }}
              >
                {Array.from({ length: latest }, (_, i) => (
                  <option key={i + 1} value={i + 1}>
                    {i + 1}
                  </option>
                ))}
              </select>
            </label>
          )}
          {matching && <h3>{matching.definition.name}</h3>}
          {choices.length > 1 && (
            <label>
              {labels.studyReportOutcome}
              <select value={selectedOutcome} onChange={(event) => setSelectedOutcome(Number(event.target.value))}>
                {choices.map((choice, index) => (
                  <option value={index} key={index}>
                    {index === 0 ? labels.studyPrimaryLabel : labels.studySecondaryLabel} · {displayOutcome(choice, journalOptions, matching?.sourceLabels)}
                  </option>
                ))}
              </select>
            </label>
          )}
          {id && version > 0 && !report && !error && <p role="status">{labels.studyReportLoading}</p>}
          {report && shownOutcome && (
            <>
              <p>
                {displayOutcome(shownOutcome, journalOptions, report.sourceLabels)}{" "}
                · {report.definition.exposure} · {report.definition.schedule}
              </p>
              {outcomeNote(shownOutcome.outcome) && (
                <p>{outcomeNote(shownOutcome.outcome)}</p>
              )}
              {report.definition.reason && (
                <p>
                  {labels.changeReason} · {report.definition.reason}
                </p>
              )}
              <details>
                <summary>{labels.phasePlan}</summary>
                {report.phases.map((p) => (
                  <p key={p.start}>
                    {p.arm} · {p.start} – {p.end}
                  </p>
                ))}
              </details>
              <div className="stats">
                {(
                  [
                    ["A", report.baseline],
                    ["B", report.intervention],
                  ] as const
                ).map(([arm, s]) => (
                  <div key={arm}>
                    <small>
                      {arm === "A"
                        ? labels.baselineArm
                        : labels.interventionArm}
                    </small>
                    <strong>{display(s.mean)}</strong>
                    <small>
                      {s.available} {labels.measurementsLower} · {s.missing}{" "}
                      {labels.missingDays} · {s.washout} {labels.washoutDays} ·{" "}
                      {s.future} {labels.futureDays}
                    </small>
                    <small>
                      {labels.adherence} {s.adherent}/{s.reported}
                    </small>
                  </div>
                ))}
              </div>
              <p>
                {report.cycleComparison ? labels.studyPooledDifference : labels.phaseDifference} ·{" "}
                {displayDifference(report.difference)}
              </p>
              <p>
                {labels.sensitivityDifference} ·{" "}
                {displayDifference(report.sensitivity.difference)}
              </p>
              {report.journalSensitivity && (
                <div>
                  <p>
                    {labels.journalSensitivityDifference} ·{" "}
                    {report.journalSensitivity.difference == null
                      ? labels.notEstimable
                      : displayDifference(report.journalSensitivity.difference)}
                  </p>
                  <small>
                    {labels.baselineArm}{" "}
                    {report.journalSensitivity.baseline.available}/
                    {report.baseline.available}
                    {" · "}
                    {labels.interventionArm}{" "}
                    {report.journalSensitivity.intervention.available}/
                    {report.intervention.available}
                    {" · "}
                    {labels.journalSensitivityCounts}
                  </small>
                </div>
              )}
              {report.cycleComparison ? (
                <ExperimentCycles comparison={report.cycleComparison} display={display} displayDifference={displayDifference} />
              ) : (
                <p>
                  {labels.blockInterval} ·{" "}
                  {report.uncertainty ? report.uncertainty.map(displayDifference).join(" – ") : labels.notEstimable}
                </p>
              )}
              <small>{labels.experimentLimits}</small>
              <details>
                <summary>{labels.studyTimeline}</summary>
                <div className="measurements">
                  {report.points.map((p) => {
                    const flags = report.journalSensitivity?.days[p.day];
                    const journalPeriods = [
                      flags?.illness && labels.studyJournalIllness,
                      flags?.vacation && labels.studyJournalVacation,
                    ]
                      .filter(Boolean)
                      .join(" · ");
                    return (
                      <div className="section-head" key={p.day}>
                        <span>
                          {p.day} · {p.arm}
                          {journalPeriods && (
                            <small>
                              {" · "}
                              {journalPeriods}
                            </small>
                          )}
                        </span>
                        <span>
                          {displayPoint(p)} {p.washout && labels.washoutDays}
                        </span>
                      </div>
                    );
                  })}
                </div>
              </details>
              {version === latest && (
                <>
                  <label>
                    {labels.checkInDay}
                    <input
                      type="date"
                      value={day}
                      min={report.phases[0].start}
                      max={report.phases.at(-1)!.end}
                      onChange={(e) => setDay(e.target.value)}
                    />
                  </label>
                  {point && day <= localDate() && (
                    <CheckIn
                      key={id + version + day + point.revision}
                      report={report}
                      point={point}
                      reload={reload}
                    />
                  )}
                  <div className="actions">
                    <button onClick={() => setEditing("revise")}>
                      {labels.reviseProtocol}
                    </button>
                    <button
                      onClick={async () => {
                        if (!window.confirm(labels.eraseExperiment)) return;
                        try {
                          await api("/experiments/" + id, "DELETE");
                          setId("");
                          setVersion(0);
                          setSelectedOutcome(0);
                          reload();
                        } catch (e) {
                          setError((e as Error).message);
                        }
                      }}
                    >
                      {labels.deletePermanently}
                    </button>
                  </div>
                </>
              )}
            </>
          )}
        </>
      )}
    </section>
  );
}
