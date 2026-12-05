import { seriesLabel, type SeriesDescriptor } from "./data";
import labels from "./locales/nl.json";

export const questionWords = (value: string) => value.normalize("NFKD").replace(/\p{M}/gu, "")
  .toLowerCase().match(/[\p{L}\p{N}]+/gu) ?? [];

export function measurementSearchTerms(series: SeriesDescriptor) {
  const metrics: Record<string, string> = labels.seriesMetricWords;
  const units: Record<string, string> = labels.seriesUnitWords;
  return [seriesLabel(series), series.metric, metrics[series.metric], units[series.unit]].join(" ");
}

export function rankQuestionChoices<T extends { key: string; label: string; searchTerms: string }>(choices: T[], query: string) {
  const terms = new Set(questionWords(query).filter(word => !labels.questionStopWords.includes(word) && word.length > 1));
  return choices.map(choice => {
    const names = new Set(questionWords(choice.searchTerms));
    return { ...choice, score: [...terms].filter(term => names.has(term)).length };
  }).sort((a, b) => b.score - a.score || a.label.localeCompare(b.label, "nl") || a.key.localeCompare(b.key));
}
