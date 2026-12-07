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

export type JournalAxis = components["schemas"]["JournalCorrelationAxis"];
type JournalAxisOption = AxisOption & { request: { journal: JournalAxis } };

const beverageFields: Readonly<Record<string, string>> = {
  coffee: "cups", tea: "cups", water: "ml", caffeine: "mg", alcohol: "glasses",
};

export function journalAxisKey(axis: JournalAxis) {
  return JSON.stringify(["journal", axis.type, axis.version, axis.field, axis.operation]);
}

export function journalAxisOptions(types: EntryType[], preserve: JournalAxis[] = []): JournalAxisOption[] {
  const seen = new Set<string>();
  const preserved = new Set(preserve.map(journalAxisKey));
  const choices: JournalAxisOption[] = [];
  for (const type of [...types].sort((a, b) => a.key.localeCompare(b.key) || b.version - a.version)) {
    for (const field of type.fields) {
      if (field.kind !== "number" && field.kind !== "scale") continue;
      const signature = JSON.stringify([type.key, field.key, field.kind, field.label, field.unit ?? "",
        field.kind === "scale" ? [field.min, field.max] : null]);
      const title = type.label === field.label ? type.label : type.label + " · " + field.label;
      const unit = field.unit || (field.kind === "scale" ? labels.scoreUnit : "");
      const addChoice = (operation: "median" | "sum" | "confirmed-sum", operationLabel: string) => {
        const journal = { type: type.key, version: type.version, field: field.key, operation };
        const key = journalAxisKey(journal);
        const identity = signature + operation;
        if (seen.has(identity) && !preserved.has(key)) return;
        seen.add(identity);
        const label = [title, unit, operationLabel, "v" + type.version].filter(Boolean).join(" · ");
        choices.push({
          key,
          label: labels.correlationJournal + " · " + label,
          axis: [title, unit, operationLabel].filter(Boolean).join(" · "),
          searchTerms: label,
          request: { journal },
        });
      };
      addChoice("median", labels.correlationJournalMedian);
      if (field.kind === "number") addChoice("sum", labels.correlationJournalSum);
      if (beverageFields[type.key] === field.key) addChoice("confirmed-sum", labels.correlationJournalConfirmed);
    }
  }
  return choices;
}
