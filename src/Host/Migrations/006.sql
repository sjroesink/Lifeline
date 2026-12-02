CREATE VIEW meal_ingredients AS
SELECT e.id AS entry_id,e.observed_at, i.ordinality AS line,
       i.item->>'name' AS food, (i.item->>'grams')::numeric AS grams, i.item->>'reference' AS reference,
       (i.item->>'kcal')::numeric AS kcal_per_100g,(i.item->>'protein')::numeric AS protein_per_100g,
       (i.item->>'carbs')::numeric AS carbs_per_100g,(i.item->>'fat')::numeric AS fat_per_100g
FROM entries e
CROSS JOIN LATERAL jsonb_array_elements(CASE WHEN jsonb_typeof(e.values_json->'ingredients')='array'
    THEN e.values_json->'ingredients' ELSE '[]'::jsonb END) WITH ORDINALITY AS i(item,ordinality)
WHERE e.type='meal' AND NOT e.deleted;
