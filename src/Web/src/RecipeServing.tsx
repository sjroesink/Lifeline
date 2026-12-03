import { useState } from "react";
import type { Ingredient, RecipeBatch, RecipePortion } from "./data";
import labels from "./locales/nl.json";

export function RecipeServing({
  batch,
  initial,
  apply,
}: {
  batch: RecipeBatch;
  initial?: number;
  apply: (recipe: RecipePortion, ingredients: Ingredient[]) => void;
}) {
  const [amount, setAmount] = useState(
    String(initial ?? Math.min(1, batch.batchServings)),
  );
  const servings = Number(amount);
  const validCount = servings >= 0.01 && servings <= batch.batchServings;
  const ingredients = batch.ingredients.map((row) => {
    if (row.grams == null) return { ...row };
    const grams =
      Math.round(row.grams * (servings / batch.batchServings) * 100) / 100;
    const { portionReference, ...rest } = row;
    return { ...rest, grams, portionOrigin: "estimated" as const };
  });
  const tooSmall = ingredients.some(
    (row) => row.grams != null && row.grams < 0.01,
  );
  return (
    <fieldset>
      <legend>{batch.name}</legend>
      <p>
        {labels.recipeYield} {batch.batchServings.toLocaleString("nl-NL")}{" "}
        {labels.servings}
      </p>
      <label>
        {labels.servingsEaten}
        <input
          type="number"
          step="any"
          value={amount}
          onChange={(event) => setAmount(event.target.value)}
        />
      </label>
      {validCount && !tooSmall && (
        <ul>
          {ingredients.map((row, i) => (
            <li key={i}>
              {row.name} ·{" "}
              {row.grams == null
                ? labels.unknown
                : row.grams.toLocaleString("nl-NL") + " g"}
              {batch.ingredients[i].grams != null && (
                <>
                  {" "}
                  ({labels.inWholeRecipe}{" "}
                  {batch.ingredients[i].grams.toLocaleString("nl-NL")} g)
                </>
              )}
            </li>
          ))}
        </ul>
      )}
      {validCount && tooSmall && (
        <p role="status">{labels.recipePortionTooSmall}</p>
      )}
      {initial != null && <p>{labels.replacePortionHint}</p>}
      <button
        type="button"
        disabled={!validCount || tooSmall}
        onClick={() => apply({ ...batch, servings }, ingredients)}
      >
        {initial == null ? labels.openPortionMeal : labels.replacePortion}
      </button>
    </fieldset>
  );
}
