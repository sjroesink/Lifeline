import { useEffect, useState } from "react";
import { ownerApi, requireData, writeHeaders } from "./data";
import type { components } from "./owner-api";
import { ShareReport } from "./ReportApproval";
import labels from "./locales/nl.json";

type Report = components["schemas"]["FoodSymptomReport"];

type Range = { day: string; days: number };

export function NamedFoodSymptom({ day, days }: Range) {
  const [names, setNames] = useState<string[]>([]);
  const [input, setInput] = useState("");
  const [selected, setSelected] = useState("");
  useEffect(() => {
    let active = true;
    setNames([]);
    ownerApi.GET("/api/v1/analyses/food-symptom/names", { params: { query: { end: day, days } } }).then(requireData)
      .then(items => { if (active) setNames(items); })
      .catch(() => { /* The owner can still enter the journal name manually. */ });
    return () => { active = false; };
  }, [day, days]);
  return <section>
    <h3>{labels.foodSymptomQuestion}</h3>
    <form onSubmit={event => { event.preventDefault(); setSelected(input.trim()); }}>
      <label>{labels.foodSymptomName}
        <input required maxLength={8000} list="food-symptom-names" value={input}
          onChange={event => { setInput(event.target.value); setSelected(""); }} />
      </label>
      <datalist id="food-symptom-names">{names.map(name => <option key={name} value={name} />)}</datalist>
      <button disabled={!input.trim()}>{labels.compareSymptom}</button>
    </form>
    {selected && <FoodComparison key={selected} day={day} days={days} symptom={selected} />}
  </section>;
}

export function FoodComparison({ day, days, symptom }: Range & { symptom?: string }) {
  const [hours, setHours] = useState(6);
  const [result, setResult] = useState<Report | null>(null);
  const [error, setError] = useState("");
  const [ingredient, setIngredient] = useState("");
  const [includeName, setIncludeName] = useState(false);
  useEffect(() => {
    let active = true;
    setResult(null);
    setError("");
    const request = symptom
      ? ownerApi.POST("/api/v1/analyses/food-symptom", { params: { header: writeHeaders }, body: { end: day, days, hours, symptom } })
      : ownerApi.GET("/api/v1/analyses/food-headache", { params: { query: { end: day, days, hours } } });
    request.then(requireData).then((report) => {
        if (active) setResult(report);
      })
      .catch((e: Error) => {
        if (active) setError(e.message);
      });
    return () => {
      active = false;
    };
  }, [day, days, hours, symptom]);
  const row =
    result?.ingredients.find((i) => i.name === ingredient) ??
    result?.ingredients[0];
  return (
    <section aria-live="polite">
      {symptom ? <h4>{symptom}</h4> : <h3>{labels.foodHeadacheQuestion}</h3>}
      <label>
        {labels.foodLookback}
        <select
          value={hours}
          onChange={(e) => { setResult(null); setHours(Number(e.target.value)); }}
        >
          {[6, 24].map((n) => (
            <option key={n} value={n}>
              {n} {labels.foodHours}
            </option>
          ))}
        </select>
      </label>
      {error ? (
        <p role="alert">{error}</p>
      ) : !result ? (
        <p role="status">{labels.calculating}</p>
      ) : (
        <>
          <p>
            {symptom ? labels.symptomPairs : labels.headachePairs} {result.eligible} / {result.onsetDays}
          </p>
          {row ? (
            <>
              <label>
                {labels.ingredient}
                <select
                  value={row.name}
                  onChange={(e) => setIngredient(e.target.value)}
                >
                  {result.ingredients.map((i) => (
                    <option key={i.name} value={i.name}>
                      {i.name}
                    </option>
                  ))}
                </select>
              </label>
              <dl>
                <div>
                  <dt>{symptom ? labels.foodBeforeSymptom : labels.foodBeforeHeadache}</dt>
                  <dd>
                    {row.onset} / {result.eligible}
                  </dd>
                </div>
                <div>
                  <dt>{labels.foodBeforeControl}</dt>
                  <dd>
                    {row.control} / {result.eligible}
                  </dd>
                </div>
                <div>
                  <dt>{labels.foodFrequencyDifference}</dt>
                  <dd>
                    {row.differencePoints == null
                      ? labels.needFivePairs
                      : Number(row.differencePoints).toLocaleString("nl-NL", {
                          maximumFractionDigits: 1,
                          signDisplay: "exceptZero",
                        }) +
                        " " +
                        labels.percentagePoints}
                  </dd>
                </div>
              </dl>
              <details>
                <summary>{labels.foodPairedCounts}</summary>
                <dl>
                  {([
                    [labels.foodOnlyAtOnset, row.onsetOnly],
                    [labels.foodOnlyAtControl, row.controlOnly],
                    [labels.foodAtBoth, row.both],
                    [labels.foodAtNeither, row.neither],
                  ] as const).map(([label, count]) => (
                    <div key={label}><dt>{label}</dt><dd>{count}</dd></div>
                  ))}
                </dl>
              </details>
              <ShareReport title={labels.shareFoodIngredient} preview={{
                tool: "compare_periods",
                selection: "matched-food-windows",
                result: {
                  method: result.method, from: result.from, end: result.end, zone: result.zone, hours: result.hours,
                  controlDaysEarlier: 7,
                  ...(symptom && includeName ? { symptom } : {}),
                  ingredient: row.name, onsetDays: result.onsetDays, eligiblePairs: result.eligible,
                  onsetOnly: row.onsetOnly, controlOnly: row.controlOnly, both: row.both, neither: row.neither,
                  differencePoints: row.differencePoints,
                  exclusions: {
                    conflicting: result.conflicting, missingControl: result.missingControl, clock: result.clock,
                    missingDiary: result.missingDiary, unknownMeals: result.unknownMeals,
                  },
                },
              }}>
                {symptom && <label className="check">
                  <input type="checkbox" checked={includeName} onChange={event => setIncludeName(event.target.checked)} />
                  {labels.shareFoodSymptomName}
                </label>}
              </ShareReport>
            </>
          ) : (
            <p>{labels.noPairedIngredients}</p>
          )}
          <details>
            <summary>{labels.foodCoverage}</summary>
            <dl>
              {(
                [
                  [symptom ? labels.noSymptomFreeDay : labels.noHeadacheFreeDay, result.missingControl],
                  [symptom ? labels.conflictingSymptom : labels.conflictingHeadache, result.conflicting],
                  [labels.ambiguousControlClock, result.clock],
                  [labels.missingFoodDiary, result.missingDiary],
                  [labels.missingMealIngredients, result.unknownMeals],
                ] as const
              ).map(([label, count]) => (
                <div key={label}>
                  <dt>{label}</dt>
                  <dd>{count}</dd>
                </div>
              ))}
            </dl>
          </details>
        </>
      )}
      <p>{symptom ? labels.foodSymptomMethod : labels.foodHeadacheMethod}</p>
    </section>
  );
}
