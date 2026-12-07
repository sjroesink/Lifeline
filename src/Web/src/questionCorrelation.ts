import { questionWords } from "./questionChoices";
import labels from "./locales/nl.json";

export type ControlledCorrelation = {
  first: string;
  second: string;
  control: string;
  lag: number;
  onOutcomeDay: boolean;
};

const syntax = labels.controlledCorrelationSyntax;
const numbers = labels.questionDateSyntax.numbers;
export const maximumCorrelationLag = 7;

const phrase = (text: string) => text.replace(/^[\s,;:.?!]+|[\s,;:.?!]+$/gu, "")
  .replace(new RegExp(syntax.trailingPeriodWord, "iu"), "").trim();

export function questionControlledCorrelation(query: string): ControlledCorrelation | "syntax" | undefined {
  if (!new RegExp(syntax.intent, "iu").test(query)) return undefined;
  const [pair, controlPhrase, ...otherControls] = query.split(new RegExp(syntax.control, "giu"));
  if (controlPhrase === undefined) return undefined;
  if (otherControls.length) return "syntax";

  const verbal = new RegExp(syntax.relationship, "iu").exec(phrase(pair));
  const between = new RegExp(syntax.between, "iu").exec(phrase(pair));
  const axes = verbal?.slice(1) ?? between?.[1].split(new RegExp(syntax.and, "iu"));
  if (axes?.length !== 2) return "syntax";
  const first = phrase(axes[0]);
  let second = phrase(axes[1]);
  const dayNumber = "\\d+|" + numbers.join("|");
  const delay = new RegExp(syntax.lag.replace("{number}", dayNumber), "iu").exec(second);
  let lag = 0;
  if (delay) {
    const number = questionWords(delay[1] ?? "")[0];
    lag = number == null ? 1 : /^\d+$/u.test(number) ? Number(number) : numbers.indexOf(number) + 1;
    second = phrase(second.slice(0, delay.index));
  } else {
    second = phrase(second.replace(new RegExp(syntax.sameDay, "iu"), ""));
  }
  if (lag > maximumCorrelationLag || new RegExp(syntax.unresolvedDelay, "iu").test(first + " " + second))
    return "syntax";

  let control = phrase(controlPhrase);
  const firstDay = new RegExp(syntax.firstDay, "iu");
  const secondDay = new RegExp(syntax.secondDay, "iu");
  const onOutcomeDay = secondDay.test(control);
  control = phrase(control.replace(onOutcomeDay ? secondDay : firstDay, ""));
  if (!first || !second || !control || new RegExp(syntax.unresolvedControlDay, "iu").test(control)) return "syntax";
  return { first, second, control, lag, onOutcomeDay };
}

export function matchCorrelationChoice<T extends { key: string; label: string; searchTerms: string }>(
  choices: T[], query: string,
) {
  const words = questionWords(query);
  const name = words.join(" ");
  const exact = choices.filter(choice => questionWords(choice.label).join(" ") === name);
  if (exact.length) return exact.length === 1 ? exact[0].key : "";

  const articles = new Set(syntax.articles);
  const terms = words.filter(word => !articles.has(word) && !labels.questionStopWords.includes(word));
  if (!terms.length) return "";
  const matches = choices.filter(choice => {
    const names = new Set(questionWords(choice.searchTerms));
    return terms.every(term => names.has(term));
  });
  return matches.length === 1 ? matches[0].key : "";
}
