import { useState } from "react";
import { api } from "./data";
import labels from "./locales/nl.json";

const questions = {
  caffeine: labels.caffeineQuestion,
  correlation: labels.correlationQuestion,
  heart: labels.heartQuestion,
};
type Topic = keyof typeof questions;
type Answer = [string, string | number][];
const normalize = (text: string) =>
  text.normalize("NFD").replace(/\p{M}/gu, "").toLowerCase();
const topics = Object.keys(questions) as Topic[];

export function JournalQuestions({ day, days }: { day: string; days: number }) {
  const [query, setQuery] = useState("");
  const [selection, setSelection] = useState<Topic | null>(null);
  const [result, setResult] = useState<Answer>([]);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");

  // Free text stays on the device. Only the selected, parameterized report goes to the server.
  const tokens = normalize(query)
    .split(/\W+/)
    .filter((word) => word.length >= 3);
  const matches = topics
    .map((topic) => {
      const words = normalize(questions[topic]).split(/\W+/);
      const score = tokens.filter((token) =>
        words.some((word) => word.startsWith(token)),
      ).length;
      return { topic, score };
    })
    .filter((item) => !tokens.length || item.score > 0)
    .sort((a, b) => b.score - a.score);

  async function answer(topic: Topic) {
    setBusy(true);
    setSelection(topic);
    setResult([]);
    setError("");
    try {
      const range = new URLSearchParams({ end: day, days: String(days) });
      if (topic === "caffeine") {
        type Comparison = {
          groups: { exposure: string; count: number }[];
          differenceMinutes: number | null;
        };
        const data = await api<Comparison>("/analyses/compare?" + range);
        const count = (group: string) =>
          data.groups.find((g) => g.exposure === group)?.count ?? 0;
        setResult([
          [labels.lateCaffeine, count("late")],
          [labels.withoutLateCaffeine, count("without")],
          [labels.unknown, count("unknown")],
          [
            labels.caffeineDifference,
            data.differenceMinutes == null
              ? labels.needFiveNights
              : Math.round(data.differenceMinutes) + " min",
          ],
        ]);
      } else if (topic === "correlation") {
        const data = await api<{
          n: number;
          missing: number;
          rho: number | null;
        }>("/analyses/correlation?x=sleep&y=hrv&lag=0&" + range);
        setResult([
          [labels.analyzedPairs, data.n],
          [labels.missingPairs, data.missing],
          ["Spearman ρ", data.rho?.toFixed(2) ?? labels.insufficientEvidence],
        ]);
      } else {
        const data = await api<{
          count: number;
          median: number | null;
          value: number | null;
        }>("/analyses/baseline?metric=rest&day=" + day);
        const rate = (value: number | null) =>
          value == null ? labels.unknown : value + " bpm";
        setResult([
          [labels.selectedDay, rate(data.value)],
          [labels.referenceDays, data.count],
          [labels.baselineMedian, rate(data.median)],
        ]);
      }
    } catch (reason) {
      setError((reason as Error).message);
    } finally {
      setBusy(false);
    }
  }
  return (
    <section className="panel">
      <h2>{labels.findQuestion}</h2>
      <input
        type="search"
        aria-label={labels.findQuestion}
        value={query}
        disabled={busy}
        onChange={(event) => {
          setQuery(event.target.value);
          setSelection(null);
          setResult([]);
          setError("");
        }}
      />
      <p>
        {matches.length ? labels.chooseQuestion : labels.noMatchingQuestion}
      </p>
      <div className="actions">
        {matches.map(({ topic }) => (
          <button
            type="button"
            disabled={busy}
            key={topic}
            aria-pressed={selection === topic}
            onClick={() => answer(topic)}
          >
            {questions[topic]}
          </button>
        ))}
      </div>
      {busy && <p role="status">{labels.calculating}</p>}
      {error && <p role="alert">{error}</p>}
      {!!result.length && selection && (
        <div aria-live="polite">
          <h3>{questions[selection]}</h3>
          <small>
            {labels.throughDay} {day} · {selection === "heart" ? 28 : days}{" "}
            {labels.days}
          </small>
          <dl>
            {result.map(([name, value]) => (
              <div key={name}>
                <dt>{name}</dt>
                <dd>{value}</dd>
              </div>
            ))}
          </dl>
        </div>
      )}
    </section>
  );
}
