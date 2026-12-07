import labels from "./locales/nl.json";

export type ThresholdDirection = keyof typeof labels.thresholdDirections;
export type ThresholdPhrase = { direction: ThresholdDirection; limit: string; after: string };
const directions = Object.keys(labels.thresholdDirections) as ThresholdDirection[];
const numberToken = String.raw`[-+−]?[0-9]+(?:(?:[.,  ][0-9]+)|(?: [0-9]{3}(?![0-9])))*(?:[eE][+-]?[0-9]+)?`;
const canonical = /^-?[0-9]{1,32}(?:\.[0-9]{1,16})?$/u;

export function thresholdNumber(text: string) {
  const value = text.trim().replace(/^−/u, "-").replace(/^\+/u, "");
  const grouped = /^-?[1-9][0-9]{0,2}(?:\.[0-9]{3})+(?:,[0-9]+)?$/u.test(value);
  const spaced = /^-?[1-9][0-9]{0,2}(?:[   ][0-9]{3})+(?:,[0-9]+)?$/u.test(value);
  const number = (grouped ? value.replaceAll(".", "") : spaced ? value.replace(/[   ]/gu, "") : value).replace(",", ".");
  return canonical.test(number) ? number : undefined;
}

export function questionThreshold(text: string) {
  const matches = directions.flatMap(direction => {
    const pattern = new RegExp("(?:" + labels.thresholdSyntax[direction] + ")\\s*(?:" + labels.thresholdArticle +
      "\\s+)?(" + numberToken + ")", "giu");
    return [...text.matchAll(pattern)].map(match => ({
      direction,
      limit: thresholdNumber(match[1]),
      index: match.index,
      end: match.index + match[0].length,
    }));
  });
  const found = matches.filter(match => !matches.some(outer => outer.index < match.index && outer.end >= match.end));
  if (!found.length) return undefined;
  const candidate = found[0];
  if (found.length !== 1) return { ambiguous: true as const, problem: "multiple", subject: text };
  if (candidate.limit == null) return { ambiguous: true as const, problem: "number", subject: text };
  const phrase: ThresholdPhrase = {
    direction: candidate.direction,
    limit: candidate.limit,
    after: text.slice(candidate.end).trimStart(),
  };
  return { ambiguous: false as const, phrase, subject: text.slice(0, candidate.index) + " " + phrase.after };
}

export function mentionedThresholdUnits(after: string, units: string[]) {
  const normalized = after.trimStart().normalize("NFKC").toLowerCase();
  const aliases: Record<string, string[]> = labels.thresholdUnitAliases;
  const matches = [...new Set([...Object.keys(aliases), ...units])].flatMap(unit =>
    [unit, ...(aliases[unit] ?? [])].filter(Boolean).map(name => ({ unit, name: name.normalize("NFKC").toLowerCase() })))
    .filter(({ name }) => normalized.startsWith(name) && !/^[\p{L}\p{N}/]/u.test(normalized.slice(name.length)));
  const length = Math.max(0, ...matches.map(match => match.name.length));
  return new Set(matches.filter(match => match.name.length === length).map(match => match.unit));
}
