import { useEffect, useState } from "react";
import { api, type EntryType } from "./data";
import { BaselineDay } from "./BaselineDay";
import { AnomalyDays } from "./AnomalyDays";
import { AlcoholHrv } from "./AlcoholHrv";
import { BedroomTemperature } from "./BedroomTemperature";
import { CorrelationExplorer } from "./CorrelationExplorer";
import { FoodComparison, NamedFoodSymptom } from "./FoodSymptom";
import { MealNutrition } from "./MealNutrition";
import { TrainingRecovery } from "./TrainingRecovery";
import { questionRange } from "./questionRange";
import { SeriesQuestion, seriesOperations } from "./SeriesQuestion";
import { SeriesCalendarReport } from "./SeriesCalendar";
import { questionCalendar } from "./questionCalendar";
import { questionClock } from "./questionClock";
import { CaffeineSleep } from "./CaffeineSleep";
import { CoffeeEnergy } from "./CoffeeEnergy";
import { EnergyTimeBand } from "./EnergyTimeBand";
import { JournalTotalQuestion } from "./JournalTotalQuestion";
import { occurrenceIntent, OccurrenceQuestion } from "./OccurrenceQuestion";
import { PeriodComparison } from "./PeriodComparison";
import { questionPeriodComparison } from "./questionPeriodComparison";
import { ThresholdQuestion } from "./ThresholdQuestion";
import { questionThreshold } from "./questionThreshold";
import { questionControlledCorrelation } from "./questionCorrelation";
import labels from "./locales/nl.json";

const questions = {
  training: labels.trainingRecoveryQuestion,
  food: labels.foodHeadacheQuestion,
  foodSymptom: labels.foodSymptomQuestion,
  nutrition: labels.mealNutritionQuestion,
  caffeine: labels.caffeineQuestion,
  coffeeEnergy: labels.coffeeEnergyQuestion,
  correlation: labels.correlationQuestion,
  headacheCorrelation: labels.headacheCorrelationQuestion,
  symptomCorrelation: labels.symptomCorrelationQuestion,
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
  types,
  day: anchor,
  days: defaultDays,
  zone,
  onDay,
}: {
  types: EntryType[];
  day: string;
  days: number;
  zone: string;
  onDay: (day: string, night?: boolean) => void;
}) {
  const [query, setQuery] = useState("");
  const [selection, setSelection] = useState<Topic | null>(null);
  const [result, setResult] = useState<Answer>([]);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");

  // The rule-based finder parses questions in the browser.
  const clock = questionClock(query);
  const occurrence = occurrenceIntent(query);
  const threshold = questionThreshold(clock.search);
  const mentionsCaffeine = new RegExp(labels.caffeineIntentPattern, "iu").test(query);
  const asksCoffeeEnergy = new RegExp(labels.coffeeEnergyIntent, "iu").test(query);
  const coffeeEnergyClock = clock.valid && !clock.caption;
  const hasSeriesClock = seriesOperations(query).length > 0 && (!!clock.caption || !clock.valid);
  const asksForTotal = new RegExp(labels.journalTotalIntent, "iu").test(query);
  const isSymptomTopic = (topic: Topic | null) => topic === "headacheCorrelation" || topic === "symptomCorrelation";
  const suggestedDays = isSymptomTopic(selection) ? Math.max(defaultDays, 30) : defaultDays;
  const search = mentionsCaffeine || asksForTotal || hasSeriesClock || threshold ? clock.search : query;
  const period = questionRange(asksCoffeeEnergy
    ? search.replace(new RegExp(labels.coffeeEnergyLastCoffee, "giu"), "$1")
    : search, anchor, suggestedDays);
  const { to: day, days } = period;
  const inferred = seriesOperations(period.search);
  const tokens = normalize(period.search)
    .split(/\W+/)
    .filter(
      (word) => word.length >= 3 && !labels.questionStopWords.includes(word),
    );
  const matches = topics.filter(topic => (!hasSeriesClock || (topic === "caffeine" && mentionsCaffeine)) &&
    (topic !== "coffeeEnergy" || coffeeEnergyClock))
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
    setSelection(topic);
    setResult([]);
    setError("");
    if (topic !== "illness") return;
    setBusy(true);
    try {
      const range = new URLSearchParams({ end: day, days: String(days) });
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
    } catch (reason) {
      setError((reason as Error).message);
    } finally {
      setBusy(false);
    }
  }
  const searchField = (
    <>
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
    </>
  );
  const controlled = questionControlledCorrelation(period.search);
  if (controlled) return (
    <section className="panel">
      {searchField}
      {!clock.valid || clock.caption ? <p role="status">{labels.correlationQuestionClockHelp}</p>
        : !period.valid || days < 7 ? <p role="status">{!period.valid ? labels.questionRangeHelp : labels.questionCorrelationMinimum}</p>
        : controlled === "syntax" ? <p role="status">{labels.correlationQuestionSyntaxHelp}</p>
        : <CorrelationExplorer key={query} day={day} days={days} types={types}
          modelQuestion="" controlledQuestion={controlled} />}
    </section>
  );
  const comparison = questionPeriodComparison(query, anchor, defaultDays);
  const calendar = questionCalendar(clock.search, anchor);
  if (threshold) return (
    <section className="panel">
      {searchField}
      {!clock.valid ? <p role="status">{labels.seriesClockHelp}</p>
        : comparison || !period.valid ? <p role="status">{labels.thresholdPeriodHelp}</p>
        : <ThresholdQuestion key={query} plan={questionThreshold(period.search) ?? threshold} types={types}
          from={period.from} to={period.to} zone={zone} clock={clock.clock} caption={clock.caption} onDay={onDay} />}
    </section>
  );
  if (comparison) return (
    <section className="panel">
      {searchField}
      {comparison.status === "ready" ? <PeriodComparison key={query} day={anchor} types={types}
        initialDates={comparison.dates} question={comparison.search} />
        : <p role="status">{comparison.status === "dates" ? labels.periodQuestionDates : labels.periodQuestionFilters}</p>}
    </section>
  );
  if (occurrence && !asksCoffeeEnergy) return (
    <section className="panel">
      {searchField}
      <OccurrenceQuestion key={query} intent={occurrence} types={types}
        anchor={anchor} days={defaultDays} onDay={onDay} />
    </section>
  );
  return (
    <section className="panel">
      {searchField}
      {calendar && <section>
        <h3>{labels.seriesCalendar}</h3>
        {!clock.valid || clock.caption ? <p role="status">{labels.seriesCalendarClockHelp}</p> :
          calendar.valid ? <SeriesCalendarReport day={anchor} question={calendar} /> :
            <p role="status">{labels.seriesCalendarRangeHelp}</p>}
      </section>}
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
      {period.valid && (matches.length > 0 || (!inferred.length && !asksForTotal)) && (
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
                || (isSymptomTopic(topic) && period.explicit && days < 10)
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
        ? <SeriesQuestion query={period.search} modelQuestion={query} inferred={inferred} clock={clock.clock} caption={clock.caption}
            from={period.from} to={period.to} days={days} zone={zone} />
        : <p role="status">{labels.seriesClockHelp}</p>)}
      {period.valid && clock.valid && (
        <JournalTotalQuestion key={query} types={types} query={period.search} suggested={asksForTotal}
          from={period.from} to={period.to} days={days} zone={zone} window={clock} />
      )}
      {period.valid &&
        days < 7 &&
        matches.some((m) => m.topic === "correlation") && (
          <small>{labels.questionCorrelationMinimum}</small>
        )}
      {period.valid && period.explicit && days < 10 && matches.some(m => m.topic === "headacheCorrelation") &&
        <small>{labels.questionHeadacheMinimum}</small>}
      {period.valid && period.explicit && days < 10 && matches.some(m => m.topic === "symptomCorrelation") &&
        <small>{labels.questionSymptomMinimum}</small>}
      {period.valid &&
        matches.some((m) => m.topic === "heart") &&
        period.explicit && <small>{labels.questionBaselineWindow}</small>}
      {busy && <p role="status">{labels.calculating}</p>}
      {error && <p role="alert">{error}</p>}
      {selection === "heart" && <BaselineDay day={day} query={period.search} />}
      {selection === "anomalies" && <AnomalyDays end={day} days={days} onDay={onDay} />}
      {selection === "energy" && <EnergyWeekdays day={day} days={days} />}
      {selection === "coffeeEnergy" && period.valid && coffeeEnergyClock && <CoffeeEnergy end={day} days={days} onDay={onDay} />}
      {selection === "caffeine" && <CaffeineSleep end={day} days={days} query={query} zone={zone} onDay={onDay} />}
      {selection === "food" && <FoodComparison day={day} days={days} />}
      {selection === "foodSymptom" && <NamedFoodSymptom day={day} days={days} />}
      {selection === "nutrition" && <MealNutrition end={day} days={days} query={period.search} onDay={onDay} />}
      {selection === "training" && <TrainingRecovery day={day} days={days} />}
      {selection === "alcohol" && <AlcoholHrv key={`${day}-${days}`} end={day} days={days} onDay={onDay} />}
      {(selection === "correlation" || isSymptomTopic(selection)) && (
        <CorrelationExplorer key={selection} day={day} days={days} types={types} startWithHeadache={selection === "headacheCorrelation"}
          startWithSymptom={selection === "symptomCorrelation"}
          modelQuestion={clock.valid && !clock.caption ? query.trim() : ""} />
      )}
      {selection === "temperature" && (
        <BedroomTemperature day={day} days={days} />
      )}
      {!!result.length && selection && (
        <div aria-live="polite">
          <h3>{questions[selection]}</h3>
          <small>
            {labels.throughDay} {day} · {days}{" "}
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
          {selection === "illness" && <p>{labels.illnessMethod}</p>}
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
      <EnergyTimeBand value={band} change={setBand} />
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
