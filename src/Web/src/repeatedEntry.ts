import { repeatValues, type EntryType, type Field, type Values } from "./data";

function accepts(field: Field, value: Values[string]) {
  switch (field.kind) {
    case "number":
    case "scale":
      return typeof value === "number" && Number.isFinite(value)
        && (field.min == null || value >= field.min) && (field.max == null || value <= field.max)
        && (field.kind !== "scale" || Number.isInteger(value));
    case "choice": return typeof value === "string" && field.options?.includes(value);
    case "text": return typeof value === "string" && value.length <= 8000 && (!field.required || !!value.trim());
    case "bool": return typeof value === "boolean";
    case "date": {
      if (typeof value !== "string" || !/^\d{4}-\d{2}-\d{2}$/.test(value)) return false;
      const date = new Date(value + "T00:00:00Z");
      return Number.isFinite(date.getTime()) && date.toISOString().slice(0, 10) === value;
    }
    case "time": return typeof value === "string" && Number.isFinite(Date.parse(value));
    case "ingredients": return Array.isArray(value) && (!field.required || value.length > 0);
    case "recipe": return typeof value === "object" && value != null && !Array.isArray(value);
    default: return false;
  }
}

export function prepareRepeat(types: EntryType[], item: { type: string; typeVersion?: number; values: Values }) {
  const versions = types.filter((type) => type.key === item.type);
  const current = versions[0];
  if (!current) return;
  const previous = item.typeVersion == null ? versions : versions.filter((type) => type.version === item.typeVersion);
  const values: Values = {};
  let review = item.typeVersion == null ? versions.length > 1 : item.typeVersion !== current.version;
  for (const [key, value] of Object.entries(repeatValues(item.type, item.values))) {
    if (current.dayConfirmation && key === "day") continue;
    const field = current.fields.find((f) => f.key === key);
    // Older unversioned shortcuts can only carry a value whose meaning is compatible in every candidate version.
    if (field && previous.length && previous.every((type) => {
      const old = type.fields.find((f) => f.key === key);
      return old?.kind === field.kind && (old.unit ?? "") === (field.unit ?? "");
    }) && accepts(field, value)) {
      values[key] = value;
    } else review = true;
  }
  const incomplete = current.fields.some((field) => field.required && values[field.key] === undefined);
  return { type: current, values, review, incomplete };
}
