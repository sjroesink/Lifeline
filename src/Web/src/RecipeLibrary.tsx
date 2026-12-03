import { useEffect, useRef, useState } from "react";
import {
  ownerApi,
  requireData,
  writeHeaders,
  type Ingredient,
  type RecipeBatch,
} from "./data";
import type { components } from "./owner-api";
import labels from "./locales/nl.json";

type RecipePage = components["schemas"]["RecipePage"];
type RecipeQuery = components["schemas"]["RecipeQuery"];

export function RecipeLibrary({
  zone,
  prepare,
  choose,
}: {
  zone: string;
  prepare: () => void;
  choose: (recipe: RecipeBatch) => void;
}) {
  const [name, setName] = useState("");
  const [query, setQuery] = useState<RecipeQuery>({ name: "" });
  const [page, setPage] = useState<RecipePage>();
  const [error, setError] = useState("");
  const [opening, setOpening] = useState(false);
  const selection = useRef<AbortController | null>(null);
  useEffect(() => () => selection.current?.abort(), []);
  useEffect(() => {
    const request = new AbortController();
    setPage(undefined);
    setError("");
    if (!navigator.onLine) {
      setError(labels.recipeSearchOffline);
      return;
    }
    ownerApi
      .POST("/api/v1/recipes/search", {
        params: { header: writeHeaders },
        body: query,
        signal: request.signal,
      })
      .then((result) => {
        if (!request.signal.aborted) setPage(requireData(result));
      })
      .catch((reason) => {
        if (!request.signal.aborted) setError(reason.message);
      });
    return () => request.abort();
  }, [query]);
  async function open(id: string) {
    const request = new AbortController();
    selection.current = request;
    setOpening(true);
    setError("");
    try {
      const recipe = requireData(
        await ownerApi.GET("/api/v1/recipes/{id}", {
          params: { path: { id } },
          signal: request.signal,
        }),
      );
      if (!request.signal.aborted)
        choose({
          ...recipe,
          batchServings: Number(recipe.batchServings),
          ingredients: recipe.ingredients as Ingredient[],
        });
    } catch (reason) {
      if (!request.signal.aborted) setError((reason as Error).message);
    } finally {
      if (!request.signal.aborted) setOpening(false);
    }
  }
  const last = page?.recipes.at(-1);
  return (
    <>
      <button type="button" onClick={prepare}>
        {labels.prepareRecipe}
      </button>
      <form
        onSubmit={(event) => {
          event.preventDefault();
          setQuery({ name: name.trim() });
        }}
      >
        <label>
          {labels.findRecipeByName}
          <input
            type="search"
            maxLength={200}
            value={name}
            onChange={(event) => setName(event.target.value)}
          />
        </label>
        <button disabled={opening}>{labels.searchRecipes}</button>
      </form>
      {error && <p role="alert">{error}</p>}
      {page && !page.recipes.length && <p>{labels.noPreparedRecipes}</p>}
      {page?.recipes.map((recipe) => (
        <p key={recipe.id}>
          <button
            type="button"
            disabled={opening}
            onClick={() => open(recipe.id)}
          >
            {recipe.name} ·{" "}
            {new Date(recipe.observedAt).toLocaleDateString("nl-NL", {
              timeZone: zone,
            })}{" "}
            · {Number(recipe.servings).toLocaleString("nl-NL")}{" "}
            {labels.servings}
          </button>
        </p>
      ))}
      {page?.hasMore && last && (
        <button
          type="button"
          disabled={opening}
          onClick={() =>
            setQuery({
              name: query.name,
              beforeAt: last.observedAt,
              beforeId: last.id,
            })
          }
        >
          {labels.olderRecipes}
        </button>
      )}
    </>
  );
}
