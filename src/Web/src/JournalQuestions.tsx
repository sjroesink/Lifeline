import { useEffect, useState } from "react";
import { api } from "./data";
import { BedroomTemperature } from "./BedroomTemperature";
import { CorrelationExplorer } from "./CorrelationExplorer";
import { FoodHeadache } from "./FoodHeadache";
import { MealNutrition } from "./MealNutrition";
import { TrainingRecovery } from "./TrainingRecovery";
import { questionRange } from "./questionRange";
import { SeriesQuestion, seriesOperations } from "./SeriesQuestion";
import { questionClock } from "./questionClock";
import labels from "./locales/nl.json";

const questions = {
  training: labels.trainingRecoveryQuestion,
  food: labels.foodHeadacheQuestion,
  nutrition: labels.mealNutritionQuestion,
  caffeine: labels.caffeineQuestion,
  correlation: labels.correlationQuestion,
  heart: labels.heartQuestion,
  alcohol: labels.alcoholHrvQuestion,
  energy: labels.weekdayEnergyQuestion,
  temperature: labels.temperatureQuestion,
  illness: labels.illnessQuestion,
  anomalies: labels.anomalyQuestion,
};
type Topic = keyof typeof questions;
type Answer = [string, string | number][];
const normalize = (text: string) =>
  text.normalize("NFD").replace(/\p{M}/gu, "").toLowerCase();
const topics = Object.keys(questions) as Topic[];

export function JournalQuestions({
  day: anchor,
  days: defaultDays,
  zone,
  onDay,
}: {
  day: string;
  days: number;
  zone: string;
  onDay: (day: string) => void;
}) {
  const [query, setQuery] = useState("");
  const [selection, setSelection] = useState<Topic | null>(null);
  const [result, setResult] = useState<Answer>([]);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");

  // Free text stays on the device. Only the selected, parameterized report goes to the server.
  const clock = questionClock(query);
  const hasSeriesClock = seriesOperations(query).length > 0 && (!!clock.caption || !clock.valid);
  const period = questionRange(hasSeriesClock ? clock.search : query, anchor, defaultDays);
  const { to: day, days } = period;
  const inferred = seriesOperations(period.search);
  const tokens = normalize(period.search)
    .split(/\W+/)
    .filter(
      (word) => word.length >= 3 && !labels.questionStopWords.includes(word),
    );
  const matches = (hasSeriesClock ? [] : topics)
    .map((topic) => {
      const words = normalize(
        questions[topic] + " " + labels.questionKeywords[topic],
      ).split(/\W+/);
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
      if (topic === "anomalies") {
        const data = await api<{
          high: number;
          low: number;
          typical: number;
          missing: number;
          insufficient: number;
          zeroMad: number;
        }>("/analyses/anomalies?metric=rest&" + range);
        setResult([
          [labels.higherThanBaseline, data.high],
          [labels.lowerThanBaseline, data.low],
          [labels.withinBaseline, data.typical],
          [labels.noUniqueReading, data.missing],
          [labels.insufficientBaseline, data.insufficient],
          [labels.zeroMad, data.zeroMad],
        ]);
        return;
      }
      if (topic === "illness") {
        const data = await api<{
          episodes: number;
          eligible: number;
          overlap: number;
          missingBaseline: number;
          days: {
            offsetDay: number;
            n: number;
            medianChange: number | null;
            medianBpm: number | null;
          }[];
        }>("/analyses/rest-before-illness?" + range);
        const rows: Answer = [
          [labels.illnessStarts, data.episodes],
          [labels.eligibleEpisodes, data.eligible],
          [labels.priorIllness, data.overlap],
          [labels.insufficientBaseline, data.missingBaseline],
        ];
        for (const row of data.days) {
          rows.push([
            row.offsetDay === 0
              ? labels.onsetDay
              : labels.relativeDay + " " + row.offsetDay,
            row.medianChange == null || row.medianBpm == null
              ? labels.noMatchedReadings
              : formatNumber(row.medianBpm) +
                " bpm · Δ " +
                (row.medianChange > 0 ? "+" : "") +
                formatNumber(row.medianChange) +
                " bpm · n=" +
                row.n,
          ]);
        }
        setResult(rows);
        return;
      }
      if (
        topic === "training" ||
        topic === "food" ||
        topic === "nutrition" ||
        topic === "energy" ||
        topic === "temperature" ||
        topic === "correlation"
      )
        return;
      if (topic === "alcohol") {
        const data = await api<{
          exposed: number;
          unexposed: number;
          exposedMedian: number | null;
          unexposedMedian: number | null;
          differenceMs: number | null;
          medianLoggedGlasses: number | null;
          unknownExposure: number;
          missingNight: number;
          missingHrv: number;
        }>("/analyses/alcohol-hrv?" + range);
        const ms = (value: number | null) =>
          value == null ? labels.unknown : formatNumber(value) + " ms";
        setResult([
          [labels.hrvAfterAlcohol, ms(data.exposedMedian)],
          [labels.exposedNights, data.exposed],
          [labels.hrvWithoutAlcohol, ms(data.unexposedMedian)],
          [labels.unexposedNights, data.unexposed],
          [
            labels.hrvDifference,
            data.differenceMs == null
              ? labels.needFiveNights
              : ms(data.differenceMs),
          ],
          [
            labels.loggedGlasses,
            data.medianLoggedGlasses == null
              ? labels.unknown
              : formatNumber(data.medianLoggedGlasses),
          ],
          [labels.unknownDrinks, data.unknownExposure],
          [labels.noHrv, data.missingHrv],
          [labels.noSleepWindow, data.missingNight],
        ]);
      } else if (topic === "caffeine") {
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
      {period.valid ? (
        <p>
          {labels.questionPeriod} · <time>{period.from}</time> –{" "}
          <time>{period.to}</time>
          {period.explicit && (
            <>
              {" "}
              · {labels.questionAnchor} {anchor}
            </>
          )}
          {!query && (
            <>
              <br />
              {labels.questionRangeTip}
            </>
          )}
        </p>
      ) : (
        <p role="status">{labels.questionRangeHelp}</p>
      )}
      {period.valid && (matches.length > 0 || !inferred.length) && (
        <p>
          {matches.length ? labels.chooseQuestion : labels.noMatchingQuestion}
        </p>
      )}
      <div className="actions">
        {matches.map(({ topic }) => (
          <button
            type="button"
            disabled={
              busy || !period.valid || (topic === "correlation" && days < 7)
            }
            key={topic}
            aria-pressed={selection === topic}
            onClick={() => answer(topic)}
          >
            {questions[topic]}
          </button>
        ))}
      </div>
      {period.valid && query.trim() && (clock.valid
        ? <SeriesQuestion query={period.search} inferred={inferred} clock={clock.clock} caption={clock.caption}
            from={period.from} to={period.to} days={days} zone={zone} />
        : <p role="status">{labels.seriesClockHelp}</p>)}
      {period.valid &&
        days < 7 &&
        matches.some((m) => m.topic === "correlation") && (
          <small>{labels.questionCorrelationMinimum}</small>
        )}
      {period.valid &&
        matches.some((m) => m.topic === "heart") &&
        period.explicit && <small>{labels.questionBaselineWindow}</small>}
      {busy && <p role="status">{labels.calculating}</p>}
      {error && <p role="alert">{error}</p>}
      {selection === "energy" && <EnergyWeekdays day={day} days={days} />}
      {selection === "food" && <FoodHeadache day={day} days={days} />}
      {selection === "nutrition" && <MealNutrition end={day} days={days} query={period.search} onDay={onDay} />}
      {selection === "training" && <TrainingRecovery day={day} days={days} />}
      {selection === "correlation" && (
        <CorrelationExplorer day={day} days={days} />
      )}
      {selection === "temperature" && (
        <BedroomTemperature day={day} days={days} />
      )}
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
          {selection === "alcohol" && <p>{labels.alcoholHrvMethod}</p>}
          {selection === "illness" && <p>{labels.illnessMethod}</p>}
          {selection === "anomalies" && <p>{labels.anomalyMethod}</p>}
        </div>
      )}
    </section>
  );
}

const formatNumber = (value: number) =>
  value.toLocaleString("nl-NL", { maximumFractionDigits: 2 });
type EnergyRow = {
  weekday: number;
  possible: number;
  reported: number;
  readings: number;
  median: number | null;
};
const bands = {
  all: labels.allHours,
  night: labels.nightHours,
  morning: labels.morningHours,
  afternoon: labels.afternoonHours,
  evening: labels.eveningHours,
};
function EnergyWeekdays({ day, days }: { day: string; days: number }) {
  const [band, setBand] = useState("all");
  const [rows, setRows] = useState<EnergyRow[]>([]);
  const [error, setError] = useState("");
  useEffect(() => {
    let active = true;
    setRows([]);
    setError("");
    api<EnergyRow[]>(
      "/analyses/energy-weekdays?" +
        new URLSearchParams({ end: day, days: String(days), band }),
    )
      .then((value) => {
        if (active) setRows(value);
      })
      .catch((e: Error) => {
        if (active) setError(e.message);
      });
    return () => {
      active = false;
    };
  }, [band, day, days]);
  return (
    <section aria-live="polite">
      <h3>{labels.weekdayEnergyQuestion}</h3>
      <label>
        {labels.timeOfDay}
        <select value={band} onChange={(e) => setBand(e.target.value)}>
          {Object.entries(bands).map(([v, name]) => (
            <option key={v} value={v}>
              {name}
            </option>
          ))}
        </select>
      </label>
      {error ? (
        <p role="alert">{error}</p>
      ) : !rows.length ? (
        <p role="status">{labels.calculating}</p>
      ) : (
        <table className="analysis-table">
          <caption>
            {labels.throughDay} {day} · {days} {labels.days}
          </caption>
          <thead>
            <tr>
              {[
                labels.weekday,
                labels.energyMedian,
                labels.reportedDays,
                labels.observations,
              ].map((label) => (
                <th key={label} scope="col">
                  {label}
                </th>
              ))}
            </tr>
          </thead>
          <tbody>
            {rows.map((row) => (
              <tr key={row.weekday}>
                <th scope="row">
                  {new Intl.DateTimeFormat("nl-NL", {
                    weekday: "short",
                    timeZone: "UTC",
                  }).format(Date.UTC(2024, 0, row.weekday))}
                </th>
                <td>{row.median == null ? "—" : formatNumber(row.median)}</td>
                <td>
                  {row.reported} / {row.possible}
                </td>
                <td>{row.readings}</td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
      <p>{labels.energyMethod}</p>
    </section>
  );
}
