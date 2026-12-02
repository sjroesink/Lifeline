import labels from "./locales/nl.json";
import { Ingredient } from "./data";
export function Ingredients({
  rows,
  update,
}: {
  rows: Ingredient[];
  update: (rows: Ingredient[]) => void;
}) {
  function patch(i: number, values: Partial<Ingredient>) {
    update(rows.map((r, j) => (i === j ? { ...r, ...values } : r)));
  }
  return (
    <fieldset>
      <legend>{labels.ingredients}</legend>
      {rows.map((r, i) => (
        <fieldset key={i}>
          <div className="pair">
            <label>
              {labels.ingredient}
              <input
                required
                maxLength={150}
                value={r.name}
                onChange={(e) => patch(i, { name: e.target.value })}
              />
            </label>
            <label>
              {labels.grams}
              <input
                type="number"
                step="any"
                min=".01"
                max="10000"
                required
                value={r.grams || ""}
                onChange={(e) => patch(i, { grams: +e.target.value })}
              />
            </label>
          </div>
          <details>
            <summary>{labels.nutritionPer100g}</summary>
            <label>
              {labels.labelVersion}
              <input
                value={r.reference ?? ""}
                onChange={(e) => patch(i, { reference: e.target.value })}
              />
            </label>
            {(["kcal", "protein", "carbs", "fat"] as const).map((k) => (
              <label key={k}>
                {
                  {
                    kcal: labels.energyKcal,
                    protein: labels.proteinGrams,
                    carbs: labels.carbsGrams,
                    fat: labels.fatGrams,
                  }[k]
                }
                <input
                  type="number"
                  step="any"
                  min="0"
                  max={k === "kcal" ? 1000 : 100}
                  value={r[k] ?? ""}
                  onChange={(e) =>
                    patch(i, {
                      [k]: e.target.value === "" ? undefined : +e.target.value,
                    })
                  }
                />
              </label>
            ))}
          </details>
          <button
            type="button"
            onClick={() => update(rows.filter((_, j) => i !== j))}
          >
            {labels.removeIngredient}
          </button>
        </fieldset>
      ))}
      <button
        type="button"
        onClick={() => update([...rows, { name: "", grams: 0 }])}
      >
        {labels.addIngredient}
      </button>
      {rows.length > 0 && (
        <p>
          {rows.every((r) => r.kcal != null)
            ? labels.derivedEnergy +
              " " +
              Math.round(
                rows.reduce(
                  (sum, r) => sum + (r.grams * (r.kcal ?? 0)) / 100,
                  0,
                ),
              ) +
              " kcal"
            : labels.missingNutrition}
        </p>
      )}
    </fieldset>
  );
}
