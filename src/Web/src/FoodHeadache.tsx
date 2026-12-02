import { useEffect, useState } from "react";
import { api } from "./data";
import labels from "./locales/nl.json";

type Report = {
  onsetDays: number;
  eligible: number;
  missingControl: number;
  conflicting: number;
  clock: number;
  missingDiary: number;
  unknownMeals: number;
  ingredients: {
    name: string;
    onset: number;
    control: number;
    differencePoints: number | null;
  }[];
};

export function FoodHeadache({ day, days }: { day: string; days: number }) {
  const [hours, setHours] = useState(6);
  const [result, setResult] = useState<Report | null>(null);
  const [error, setError] = useState("");
  const [ingredient, setIngredient] = useState("");
  useEffect(() => {
    let active = true;
    setResult(null);
    setError("");
    api<Report>(
      "/analyses/food-headache?" +
        new URLSearchParams({
          end: day,
          days: String(days),
          hours: String(hours),
        }),
    )
      .then((report) => {
        if (active) setResult(report);
      })
      .catch((e: Error) => {
        if (active) setError(e.message);
      });
    return () => {
      active = false;
    };
  }, [day, days, hours]);
  const row =
    result?.ingredients.find((i) => i.name === ingredient) ??
    result?.ingredients[0];
  return (
    <section aria-live="polite">
      <h3>{labels.foodHeadacheQuestion}</h3>
      <label>
        {labels.foodLookback}
        <select
          value={hours}
          onChange={(e) => setHours(Number(e.target.value))}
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
            {labels.headachePairs} {result.eligible} / {result.onsetDays}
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
                  <dt>{labels.foodBeforeHeadache}</dt>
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
                      : row.differencePoints.toLocaleString("nl-NL", {
                          maximumFractionDigits: 1,
                          signDisplay: "exceptZero",
                        }) +
                        " " +
                        labels.percentagePoints}
                  </dd>
                </div>
              </dl>
            </>
          ) : (
            <p>{labels.noPairedIngredients}</p>
          )}
          <details>
            <summary>{labels.foodCoverage}</summary>
            <dl>
              {(
                [
                  [labels.noHeadacheFreeDay, result.missingControl],
                  [labels.conflictingHeadache, result.conflicting],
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
      <p>{labels.foodHeadacheMethod}</p>
    </section>
  );
}
