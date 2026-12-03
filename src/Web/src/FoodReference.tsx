import { useState } from "react";
import type { Ingredient } from "./data";
import labels from "./locales/nl.json";

type Food = Pick<Ingredient, "name" | "kcal" | "protein" | "fat" | "carbs"> & {
  id: number;
};
const asset = new URL("./sr-legacy-2018-04.json", import.meta.url).href;
export const foodReferencePrefix = "USDA SR Legacy 2018-04 · FDC ";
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

export function FoodReference({
  apply,
}: {
  apply: (food: Ingredient) => void;
}) {
  const [query, setQuery] = useState("");
  const [foods, setFoods] = useState<Food[]>([]);
  const [failed, setFailed] = useState(false);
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
            apply({
              name: food.name.slice(0, 150),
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
    </details>
  );
}
