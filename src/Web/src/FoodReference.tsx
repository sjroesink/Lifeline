import { useState } from "react";
import type { Ingredient } from "./data";
import labels from "./locales/nl.json";

type Portion = {
  id: number;
  description: string;
  amount: number;
  grams: number;
};
type Food = Pick<Ingredient, "name" | "kcal" | "protein" | "fat" | "carbs"> & {
  id: number;
  portions?: Portion[];
};
const asset = new URL("./sr-legacy-2018-04.json", import.meta.url).href;
const source = "USDA SR Legacy 2018-04";
export const foodReferencePrefix = source + " · FDC ";
let catalog: Promise<Food[]> | undefined;
const aliases = new Map(
  Object.entries(labels.foodSearchAliases).flatMap(([term, spellings]) =>
    spellings.map((spelling) => [spelling, term] as const),
  ),
);

function loadCatalog() {
  catalog ??= fetch(asset)
    .then(async (response) => {
      if (!response.ok) throw new Error("Food reference unavailable.");
      return (await response.json()) as Food[];
    })
    .catch((error) => {
      catalog = undefined;
      throw error;
    });
  return catalog;
}

function HouseholdMeasure({
  food,
  saved,
  apply,
}: {
  food: Food;
  saved: Ingredient["portionReference"];
  apply: (change: Partial<Ingredient>) => void;
}) {
  const [id, setId] = useState(saved?.portionId ?? 0);
  const [quantity, setQuantity] = useState(saved?.quantity.toString() ?? "");
  const portion = food.portions?.find((p) => p.id === id);
  const grams = portion
    ? Math.round((Number(quantity) / portion.amount) * portion.grams * 100) /
      100
    : 0;
  const valid = grams >= 0.01 && grams <= 10000;
  if (!food.portions?.length) return <p>{labels.noHouseholdMeasures}</p>;
  return (
    <fieldset>
      <legend>{labels.estimateFoodWeight}</legend>
      <label>
        {labels.householdMeasure}
        <select
          value={id}
          onChange={(event) => {
            const next = food.portions?.find(
              (p) => p.id === Number(event.target.value),
            );
            setId(next?.id ?? 0);
            setQuantity(next?.amount.toString() ?? "");
          }}
        >
          <option value={0}>{labels.chooseMeasure}</option>
          {food.portions.map((p) => (
            <option key={p.id} value={p.id}>
              {p.amount.toLocaleString("nl-NL")} {p.description} (
              {p.grams.toLocaleString("nl-NL")} g)
            </option>
          ))}
        </select>
      </label>
      {portion && (
        <>
          <label>
            {labels.quantityConsumed} ({portion.description})
            <input
              type="number"
              step="any"
              value={quantity}
              onChange={(event) => setQuantity(event.target.value)}
            />
          </label>
          <button
            type="button"
            disabled={!valid}
            onClick={() =>
              apply({
                grams,
                portionOrigin: "estimated",
                portionReference: {
                  source,
                  foodId: food.id,
                  portionId: portion.id,
                  description: portion.description,
                  referenceAmount: portion.amount,
                  referenceGrams: portion.grams,
                  quantity: Number(quantity),
                },
              })
            }
          >
            {labels.applyWeightEstimate}
            {valid && ` (${grams.toLocaleString("nl-NL")} g)`}
          </button>
        </>
      )}
    </fieldset>
  );
}

export function FoodReference({
  ingredient,
  apply,
}: {
  ingredient: Ingredient;
  apply: (change: Partial<Ingredient>) => void;
}) {
  const [query, setQuery] = useState("");
  const [foods, setFoods] = useState<Food[]>([]);
  const [failed, setFailed] = useState(false);
  const sourceId = ingredient.reference?.startsWith(foodReferencePrefix)
    ? Number(
        ingredient.reference.slice(foodReferencePrefix.length).split(" · ")[0],
      )
    : ingredient.portionReference?.source === source
      ? ingredient.portionReference.foodId
      : undefined;
  const selected = foods.find((food) => food.id === sourceId);
  const terms = query
    .toLowerCase()
    .trim()
    .split(/\s+/)
    .map((term) => aliases.get(term) ?? term);
  const matches =
    query.trim().length < 2
      ? []
      : foods.filter((food) => {
          const name = food.name.toLowerCase();
          return terms.every((term) => name.includes(term));
        });
  async function load() {
    setFailed(false);
    try {
      setFoods(await loadCatalog());
    } catch {
      setFailed(true);
    }
  }
  return (
    <details
      onToggle={(event) => {
        if (event.currentTarget.open) void load();
      }}
    >
      <summary>{labels.findFoodReference}</summary>
      <label>
        {labels.foodSearch}
        <input
          type="search"
          value={query}
          onChange={(event) => setQuery(event.target.value)}
        />
      </label>
      {failed && (
        <button type="button" onClick={load}>
          {labels.retryFoodCatalog}
        </button>
      )}
      {foods.length > 0 && query.trim().length >= 2 && !matches.length && (
        <p role="status">{labels.noFoodMatches}</p>
      )}
      {matches.length > 12 && <p role="status">{labels.narrowFoodSearch}</p>}
      {matches.slice(0, 12).map((food) => (
        <button
          key={food.id}
          type="button"
          onClick={() => {
            const previousName = selected?.name.slice(0, 150);
            apply({
              name:
                ingredient.name.trim() && ingredient.name !== previousName
                  ? ingredient.name
                  : food.name.slice(0, 150),
              ...(ingredient.portionReference &&
              ingredient.portionReference.foodId !== food.id
                ? {
                    grams: undefined,
                    portionOrigin: undefined,
                    portionReference: undefined,
                  }
                : {}),
              kcal: food.kcal,
              protein: food.protein,
              fat: food.fat,
              carbs: food.carbs,
              nutritionOrigin: "reference",
              reference: foodReferencePrefix + food.id + " · " + food.name,
            });
            setQuery("");
          }}
        >
          {food.name}
        </button>
      ))}
      {selected && (
        <HouseholdMeasure
          key={selected.id}
          food={selected}
          saved={ingredient.portionReference}
          apply={apply}
        />
      )}
    </details>
  );
}
