import { useEffect, useRef, useState } from "react";
import { ownerApi, requireData, writeHeaders } from "./data";
import labels from "./locales/nl.json";

export type HomeSelection = { attribute: string; unitAttribute: string; fixedUnit: string };
export const mainState: HomeSelection = { attribute: "", unitAttribute: "", fixedUnit: "" };

export function homeFields(selection: HomeSelection) {
  if (!selection.attribute) return {};
  return {
    attribute: selection.attribute,
    unitAttribute: selection.unitAttribute || undefined,
    fixedUnit: selection.fixedUnit || undefined,
  };
}

export function HomeFieldSelector({ entity, token, selection, change }: {
  entity: string;
  token: string | null;
  selection: HomeSelection;
  change: (value: HomeSelection) => void;
}) {
  const [names, setNames] = useState<string[]>([]);
  const [sample, setSample] = useState("");
  const [busy, setBusy] = useState(false);
  const serial = useRef(0);
  useEffect(() => {
    setNames([]);
  }, [entity, token]);
  useEffect(() => {
    setSample("");
    setBusy(false);
    return () => { serial.current++; };
  }, [entity, token, selection]);

  async function preview() {
    const request = ++serial.current;
    setBusy(true);
    try {
      const result = requireData(await ownerApi.POST("/api/v1/connections/home-preview", {
        params: { header: writeHeaders },
        body: { entity, token, ...homeFields(selection) },
      }));
      if (request === serial.current) {
        setNames(result.attributes);
        setSample([result.value ?? labels.unknown, result.unit].filter(Boolean).join(" "));
      }
    } catch (error) {
      if (request === serial.current)
        setSample(error instanceof Error ? error.message : labels.unknown);
    } finally {
      if (request === serial.current) setBusy(false);
    }
  }
  return <>
    <label>{labels.homeField}
      <input list="home-field-names" maxLength={128} placeholder={labels.homeMainState}
        value={selection.attribute} onChange={(e) => change({ ...mainState, attribute: e.target.value })} />
      <datalist id="home-field-names">{names.map(name => <option key={name} value={name} />)}</datalist>
      <small>{labels.homeFieldHelp}</small>
    </label>
    {selection.attribute && <>
      <label>{labels.homeUnitAttribute}
        <input maxLength={128} placeholder="temperature_unit" value={selection.unitAttribute}
          onChange={(e) => change({ ...selection, unitAttribute: e.target.value })} />
      </label>
      <label>{labels.homeFixedUnit}
        <input maxLength={32} placeholder="°C" value={selection.fixedUnit}
          onChange={(e) => change({ ...selection, fixedUnit: e.target.value })} />
      </label>
    </>}
    <button type="button" disabled={!entity || token === "" || busy} onClick={preview}>{labels.homePreview}</button>
    {sample && <p role="status">{sample}</p>}
  </>;
}
