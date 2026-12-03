import labels from "./locales/nl.json";
import { Ingredient } from "./data";
import { FoodReference, foodReferencePrefix } from "./FoodReference";
const nutrients = ["kcal", "protein", "carbs", "fat"] as const;
const nutrientNames = {
  kcal: labels.energyKcal,
  protein: labels.proteinGrams,
  carbs: labels.carbsGrams,
  fat: labels.fatGrams,
};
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
                value={r.grams ?? ""}
                onChange={(e) =>
                  patch(
                    i,
                    e.target.value === ""
                      ? {
                          grams: undefined,
                          portionOrigin: undefined,
                          portionReference: undefined,
                        }
                      : {
                          grams: +e.target.value,
                          ...(r.portionReference
                            ? {
                                portionOrigin: undefined,
                                portionReference: undefined,
                              }
                            : {}),
                        },
                  )
                }
              />
            </label>
          </div>
          <FoodReference ingredient={r} apply={(change) => patch(i, change)} />
          {r.portionReference && (
            <p>
              {labels.portionCalculation}{" "}
              {r.portionReference.quantity.toLocaleString("nl-NL")}{" "}
              {r.portionReference.description}
              {" ≈ "}
              {r.grams?.toLocaleString("nl-NL")} g{" · "}
              {labels.referenceMeasure}{" "}
              {r.portionReference.referenceAmount.toLocaleString("nl-NL")}{" "}
              {r.portionReference.description} ={" "}
              {r.portionReference.referenceGrams.toLocaleString("nl-NL")} g
              {" · "}
              {r.portionReference.source} · FDC {r.portionReference.foodId}
            </p>
          )}
          {r.grams != null && (
            <label>
              {labels.portionOrigin}
              <select
                value={r.portionOrigin ?? ""}
                onChange={(e) =>
                  patch(i, {
                    portionReference: undefined,
                    portionOrigin:
                      (e.target.value as Ingredient["portionOrigin"]) ||
                      undefined,
                  })
                }
              >
                <option value="">{labels.unknown}</option>
                <option value="measured">{labels.portionMeasured}</option>
                <option value="estimated">{labels.portionEstimated}</option>
                <option value="reported">{labels.portionReported}</option>
              </select>
            </label>
          )}
          <details>
            <summary>{labels.nutritionPer100g}</summary>
            <label>
              {labels.nutritionOrigin}
              <select
                value={r.nutritionOrigin ?? ""}
                onChange={(e) =>
                  patch(i, {
                    ...(r.reference?.startsWith(foodReferencePrefix)
                      ? { reference: undefined }
                      : {}),
                    nutritionOrigin:
                      (e.target.value as Ingredient["nutritionOrigin"]) ||
                      undefined,
                  })
                }
              >
                <option value="">{labels.unknown}</option>
                <option value="reference">{labels.nutritionReference}</option>
                <option value="estimated">{labels.nutritionEstimated}</option>
              </select>
            </label>
            <label>
              {labels.labelVersion}
              <input
                required={r.nutritionOrigin === "reference"}
                value={r.reference ?? ""}
                onChange={(e) => patch(i, { reference: e.target.value })}
              />
            </label>
            {nutrients.map((k) => (
              <label key={k}>
                {nutrientNames[k]}
                <input
                  type="number"
                  step="any"
                  min="0"
                  max={k === "kcal" ? 1000 : 100}
                  value={r[k] ?? ""}
                  onChange={(e) =>
                    patch(i, {
                      ...(r.reference?.startsWith(foodReferencePrefix)
                        ? { nutritionOrigin: "estimated", reference: undefined }
                        : {}),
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
      <button type="button" onClick={() => update([...rows, { name: "" }])}>
        {labels.addIngredient}
      </button>
      {rows.length > 0 && (
        <>
          <table className="analysis-table">
            <caption>{labels.nutritionTotals}</caption>
            <thead>
              <tr>
                <th scope="col">{labels.nutrient}</th>
                <th scope="col">{labels.value}</th>
                <th scope="col">{labels.nutritionCompleteness}</th>
              </tr>
            </thead>
            <tbody>
              {nutrients.map((k) => {
                const amounts = rows.flatMap((row) =>
                  row.grams != null && row[k] != null
                    ? [(row.grams * row[k]) / 100]
                    : [],
                );
                const total =
                  amounts.length === rows.length
                    ? amounts.reduce((sum, value) => sum + value, 0)
                    : null;
                return (
                  <tr key={k}>
                    <th scope="row">{nutrientNames[k]}</th>
                    <td>
                      {total == null
                        ? labels.unknown
                        : total.toLocaleString("nl-NL", {
                            maximumFractionDigits: k === "kcal" ? 0 : 1,
                          })}
                    </td>
                    <td>
                      {amounts.length} / {rows.length}
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
          {rows.some(
            (r) =>
              r.portionOrigin === "estimated" ||
              r.nutritionOrigin === "estimated",
          ) && <p>{labels.nutritionEstimatedInput}</p>}
          <p>{labels.nutritionMethod}</p>
        </>
      )}
    </fieldset>
  );
}
