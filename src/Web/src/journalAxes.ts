import type { EntryType } from "./data";
import type { components } from "./owner-api";
import labels from "./locales/nl.json";

export type AxisOption = {
  key: string;
  label: string;
  axis: string;
  searchTerms: string;
  request: components["schemas"]["CorrelationAxis"];
};

const beverageFields: Readonly<Record<string, string>> = {
  coffee: "cups", tea: "cups", water: "ml", caffeine: "mg", alcohol: "glasses",
};

export function journalAxisOptions(types: EntryType[]): AxisOption[] {
  const seen = new Set<string>();
  const choices: AxisOption[] = [];
  for (const type of [...types].sort((a, b) => a.key.localeCompare(b.key) || b.version - a.version)) {
    for (const field of type.fields) {
      if (field.kind !== "number" && field.kind !== "scale") continue;
      const signature = JSON.stringify([type.key, field.key, field.kind, field.label, field.unit ?? "",
        field.kind === "scale" ? [field.min, field.max] : null]);
      if (seen.has(signature)) continue;
      seen.add(signature);
      const title = type.label === field.label ? type.label : type.label + " · " + field.label;
      const unit = field.unit || (field.kind === "scale" ? labels.scoreUnit : "");
      const makeChoice = (operation: "median" | "sum" | "confirmed-sum", operationLabel: string): AxisOption => {
        const label = [title, unit, operationLabel, "v" + type.version].filter(Boolean).join(" · ");
        return {
          key: JSON.stringify(["journal", type.key, type.version, field.key, operation]),
          label: labels.correlationJournal + " · " + label,
          axis: [title, unit, operationLabel].filter(Boolean).join(" · "),
          searchTerms: label,
          request: { journal: { type: type.key, version: type.version, field: field.key, operation } },
        };
      };
      choices.push(makeChoice("median", labels.correlationJournalMedian));
      if (field.kind === "number") choices.push(makeChoice("sum", labels.correlationJournalSum));
      if (beverageFields[type.key] === field.key) choices.push(makeChoice("confirmed-sum", labels.correlationJournalConfirmed));
    }
  }
  return choices;
}
