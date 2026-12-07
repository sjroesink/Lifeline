import { useState } from "react";
import type { AxisOption } from "./journalAxes";
import { matchCorrelationChoice, maximumCorrelationLag, type ControlledCorrelation } from "./questionCorrelation";
import labels from "./locales/nl.json";

type Selection = { first: string; second: string; control: string; lag: number; onOutcomeDay: boolean };
type Axis = "first" | "second" | "control";

export function ControlledCorrelationProposal({ question, options, controls, from, to, apply }: {
  question: ControlledCorrelation;
  options: AxisOption[];
  controls: AxisOption[];
  from: string;
  to: string;
  apply: (selection: Selection) => void;
}) {
  const [draft, setDraft] = useState<Selection>(() => {
    const first = matchCorrelationChoice(options, question.first);
    const requestedSecond = matchCorrelationChoice(options, question.second);
    const second = first === requestedSecond ? "" : requestedSecond;
    const requestedControl = matchCorrelationChoice(controls, question.control);
    const control = requestedControl === first || requestedControl === second ? "" : requestedControl;
    return { first, second, control,
      lag: question.lag, onOutcomeDay: question.onOutcomeDay };
  });
  const fields: { axis: Axis; label: string; choices: AxisOption[] }[] = [
    { axis: "first", label: labels.firstMetric, choices: options },
    { axis: "second", label: labels.secondMetric, choices: options },
    { axis: "control", label: labels.correlationControlMetric, choices: controls },
  ];
  const complete = fields.every(({ axis, choices }) => choices.some(option => option.key === draft[axis]));
  return <form onSubmit={event => {
    event.preventDefault();
    if (complete) apply(draft);
  }}>
    <h3>{labels.correlationQuestionReview}</h3>
    <p>{labels.questionPeriod} · <time>{from}</time> – <time>{to}</time></p>
    <div className="correlation-selectors">
      {fields.map(({ axis, label, choices }) => {
        const selectedElsewhere = new Set(fields.filter(field => field.axis !== axis).map(field => draft[field.axis]));
        return <label key={axis}>{label}
          <select value={draft[axis]} onChange={event => setDraft({ ...draft, [axis]: event.target.value })}>
            <option value="">{labels.correlationQuestionPick}</option>
            {choices.filter(option => !selectedElsewhere.has(option.key)).map(option =>
              <option key={option.key} value={option.key}>{option.label}</option>)}
          </select>
        </label>;
      })}
    </div>
    {!complete && <p>{labels.correlationQuestionAmbiguous}</p>}
    <label>{labels.lagDays}
      <select value={draft.lag} onChange={event => setDraft({ ...draft, lag: Number(event.target.value) })}>
        {Array.from({ length: maximumCorrelationLag + 1 }, (_, index) =>
          <option value={index} key={index}>{index}</option>)}
      </select>
    </label>
    {draft.lag > 0 && <label>{labels.correlationControlDay}
      <select value={draft.onOutcomeDay ? "second" : "first"} onChange={event =>
        setDraft({ ...draft, onOutcomeDay: event.target.value === "second" })}>
        <option value="first">{labels.correlationControlFirstDay}</option>
        <option value="second">{labels.correlationControlSecondDay}</option>
      </select>
    </label>}
    <button type="submit" disabled={!complete}>{labels.correlationQuestionCalculate}</button>
  </form>;
}
