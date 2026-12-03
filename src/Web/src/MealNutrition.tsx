import { useEffect, useState } from "react";
import { ownerApi, requireData } from "./data";
import type { components } from "./owner-api";
import labels from "./locales/nl.json";
import { ShareReport } from "./ReportApproval";

type Report = components["schemas"]["MealNutritionReport"];
const nutrients = {
  kcal: labels.energyKcal,
  protein: labels.proteinGrams,
  carbs: labels.carbsGrams,
  fat: labels.fatGrams,
};
type Nutrient = keyof typeof nutrients;
const display = (amount: number | string | null | undefined, unit: string) =>
  amount == null
    ? labels.unknown
    : Number(amount).toLocaleString("nl-NL", { maximumFractionDigits: 2 }) +
      " " +
      unit;

function Trend({ report }: { report: Report }) {
  const amounts = report.days.flatMap((row) =>
    row.total == null ? [] : [Number(row.total)],
  );
  if (!amounts.length) return null;
  const max = Math.max(...amounts);
  return (
    <figure className="series-history">
      <figcaption>
        {labels.completeMealTrend} · {report.unit}
      </figcaption>
      <svg
        viewBox="0 0 516 128"
        role="img"
        aria-label={labels.completeMealTrend}
      >
        <line x1="58" x2="496" y1="100" y2="100" />
        <text x="2" y="12">
          {max.toLocaleString("nl-NL", { maximumFractionDigits: 1 })}
        </text>
        <text x="2" y="102">
          0
        </text>
        <text x="58" y="123">
          {report.from}
        </text>
        <text x="496" y="123" textAnchor="end">
          {report.to}
        </text>
        {report.days.map((row, i) =>
          row.total == null ? null : (
            <circle
              key={row.day}
              cx={
                report.days.length === 1
                  ? 277
                  : 58 + (438 * i) / (report.days.length - 1)
              }
              cy={max ? 100 - (90 * Number(row.total)) / max : 100}
              r={report.days.length > 60 ? 1.8 : 3.5}
            >
              <title>
                {row.day} · {display(row.total, report.unit)}
              </title>
            </circle>
          ),
        )}
      </svg>
    </figure>
  );
}

export function MealNutrition({
  end,
  days,
  query,
  onDay,
}: {
  end: string;
  days: number;
  query: string;
  onDay: (day: string) => void;
}) {
  const [nutrient, setNutrient] = useState<Nutrient>(() => {
    const words = query.toLowerCase().split(/[^\p{L}]+/u);
    return (
      (Object.keys(nutrients) as Nutrient[]).find((key) =>
        labels.mealNutrientTerms[key].some((term) => words.includes(term)),
      ) ?? "kcal"
    );
  });
  const [report, setReport] = useState<Report>();
  const [error, setError] = useState("");
  const [offset, setOffset] = useState(0);
  useEffect(() => {
    const request = new AbortController();
    setError("");
    setReport(undefined);
    setOffset(0);
    ownerApi
      .GET("/api/v1/analyses/meal-nutrition", {
        params: { query: { end, days, nutrient } },
        signal: request.signal,
      })
      .then(requireData)
      .then((data) => {
        if (!request.signal.aborted) setReport(data);
      })
      .catch((reason) => {
        if (!request.signal.aborted) setError(reason.message);
      });
    return () => request.abort();
  }, [end, days, nutrient]);
  const visible = report?.nutrient === nutrient ? report : undefined;
  const pageSize = 7;
  return (
    <section>
      <h3>{labels.mealNutrition}</h3>
      <label>
        {labels.nutrient}
        <select
          value={nutrient}
          onChange={(event) => setNutrient(event.target.value as Nutrient)}
        >
          {Object.entries(nutrients).map(([key, title]) => (
            <option key={key} value={key}>
              {title}
            </option>
          ))}
        </select>
      </label>
      <p>{labels.mealNutritionScope}</p>
      {error && <p role="alert">{error}</p>}
      {!visible && !error && <p role="status">{labels.calculating}</p>}
      {visible && (
        <>
          <p>
            {labels.meanCompleteMealDays}{" "}
            <strong>{display(visible.dailyMean, visible.unit)}</strong>
            {" · "}
            {visible.completeDays} / {visible.days.length} {labels.days} ·{" "}
            {visible.zone}
          </p>
          <Trend report={visible} />
          <ShareReport
            title={labels.shareMealNutrition}
            preview={{
              tool: "summarize_period",
              selection: "meal-nutrition",
              result: {
                method: visible.method,
                nutrient: visible.nutrient,
                unit: visible.unit,
                from: visible.from,
                to: visible.to,
                zone: visible.zone,
                dailyMean: visible.dailyMean,
                completeDays: visible.completeDays,
                daysInPeriod: visible.days.length,
                completeDaysWithEstimates: visible.days.filter(
                  (d) => d.total != null && Number(d.estimatedIngredients) > 0,
                ).length,
              },
            }}
          />
          <table className="analysis-table period-table">
            <caption>{labels.mealNutritionByDay}</caption>
            <thead>
              <tr>
                <th scope="col">{labels.selectedDay}</th>
                <th scope="col">{labels.mealDayTotal}</th>
                <th scope="col">{labels.mealKnownSubtotal}</th>
                <th scope="col">{labels.mealCoverage}</th>
              </tr>
            </thead>
            <tbody>
              {visible.days
                .slice()
                .reverse()
                .slice(offset, offset + pageSize)
                .map((row) => (
                  <tr key={row.day}>
                    <th scope="row">
                      <button type="button" onClick={() => onDay(row.day)}>
                        {row.day}
                      </button>
                    </th>
                    <td>{display(row.total, visible.unit)}</td>
                    <td>
                      {display(row.knownAmount ?? row.total, visible.unit)}
                      {Number(row.estimatedIngredients) > 0 && (
                        <small>{labels.includesEstimate}</small>
                      )}
                    </td>
                    <td>
                      {row.confirmed
                        ? labels.foodDayConfirmed
                        : labels.foodDayUnconfirmed}
                      <small>
                        {row.meals} {labels.mealsCountLabel} ·{" "}
                        {row.knownIngredients}/{row.ingredients}{" "}
                        {labels.ingredients.toLowerCase()}
                      </small>
                      {Number(row.unlistedMeals) > 0 && (
                        <small>
                          {row.unlistedMeals} {labels.mealsWithoutList}
                        </small>
                      )}
                    </td>
                  </tr>
                ))}
            </tbody>
          </table>
          {visible.days.length > pageSize && (
            <div className="actions">
              <button
                disabled={offset === 0}
                onClick={() => setOffset(offset - pageSize)}
              >
                {labels.newerMealDays}
              </button>
              <button
                disabled={offset + pageSize >= visible.days.length}
                onClick={() => setOffset(offset + pageSize)}
              >
                {labels.olderMealDays}
              </button>
            </div>
          )}
        </>
      )}
    </section>
  );
}
