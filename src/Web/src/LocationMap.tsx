import { useEffect, useRef, useState } from "react";
import Map from "ol/Map.js";
import View from "ol/View.js";
import Feature from "ol/Feature.js";
import type RenderFeature from "ol/render/Feature.js";
import VectorSource from "ol/source/Vector.js";
import VectorLayer from "ol/layer/Vector.js";
import VectorTileLayer from "ol/layer/VectorTile.js";
import Point from "ol/geom/Point.js";
import LineString from "ol/geom/LineString.js";
import { fromLonLat, toLonLat } from "ol/proj.js";
import { boundingExtent, createEmpty, extend, isEmpty } from "ol/extent.js";
import { defaults as interactions } from "ol/interaction/defaults.js";
import { Attribution, ScaleLine, Zoom } from "ol/control.js";
import { Text, Circle, Fill, Stroke, Style } from "ol/style.js";
import TopoJSON from "ol/format/TopoJSON.js";
import { PMTilesVectorSource } from "ol-pmtiles";
import { PMTiles, TileType } from "pmtiles";
import world from "world-atlas/countries-110m.json";
import labels from "./locales/nl.json";
import type { Coordinate, LocationItem, LocationKind } from "./locationHistory";
import "ol/ol.css";

const colors: Record<LocationKind, string> = {
  "manual-visit": "#8a671b",
  "manual-trip": "#8a671b",
  visit: "#176451",
  "google-trip": "#7051a9",
  "google-path": "#6741a4",
  phone: "#aa461d",
  "phone-stop": "#176451",
  "phone-trip": "#aa461d",
  "phone-gap": "#68717e",
  simulation: "#68717e",
  fix: "#75668f",
};

const regularStyles = styles(false),
  selectedStyles = styles(true);
function styles(selected: boolean) {
  return Object.fromEntries(
    Object.entries(colors).map(([kind, color]) => {
      const stop =
        kind === "visit" || kind === "phone-stop" || kind === "manual-visit";
      return [
        kind,
        new Style({
          zIndex: selected
            ? 30
            : stop
              ? 8
              : kind === "phone-trip"
                ? 6
                : kind === "fix"
                  ? 0
                  : 4,
          stroke: new Stroke({
            color,
            width: selected ? 5 : kind === "phone" ? 2 : 3.2,
            lineDash:
              kind === "google-trip" || kind === "simulation"
                ? [7, 5]
                : undefined,
          }),
          image: new Circle({
            radius: selected ? 8 : kind === "fix" ? 2.8 : stop ? 6.5 : 4.5,
            fill: new Fill({ color }),
            stroke: new Stroke({ color: "#fffefa", width: selected ? 3 : 1.4 }),
          }),
        }),
      ];
    }),
  ) as Record<LocationKind, Style>;
}

const worldName = new Style({
  text: new Text({
    font: "12px Andika, sans-serif",
    overflow: true,
    fill: new Fill({ color: "#647468" }),
    stroke: new Stroke({ color: "#eef0e5", width: 3 }),
  }),
});
const worldLand = new Style({
  fill: new Fill({ color: "#e9ecdf" }),
  stroke: new Stroke({ color: "#aebbb0", width: 0.8 }),
});

const localStyles = {
  earth: new Style({ fill: new Fill({ color: "#eeefe5" }) }),
  landuse: new Style({ fill: new Fill({ color: "#dce7cf" }) }),
  water: new Style({
    fill: new Fill({ color: "#b3d3de" }),
    stroke: new Stroke({ color: "#9ebfca", width: 0.6 }),
  }),
  buildings: new Style({ fill: new Fill({ color: "#d5d4cb" }) }),
  roads: new Style({ stroke: new Stroke({ color: "#faf7f0", width: 2 }) }),
  highways: new Style({ stroke: new Stroke({ color: "#d7ad72", width: 1.9 }) }),
  boundaries: new Style({
    stroke: new Stroke({ color: "#a7b2a1", width: 0.75, lineDash: [4, 3] }),
  }),
  places: new Style({
    text: new Text({
      font: "600 12px Andika, sans-serif",
      fill: new Fill({ color: "#294438" }),
      stroke: new Stroke({ color: "#fbfaf3", width: 4 }),
    }),
  }),
  roadName: new Style({
    text: new Text({
      font: "11px Andika, sans-serif",
      placement: "line",
      fill: new Fill({ color: "#52645a" }),
      stroke: new Stroke({ color: "#fbfaf3", width: 3 }),
    }),
  }),
};

function localStyle(feature: RenderFeature, resolution: number) {
  const layer: unknown = feature.get("layer");
  const name = feature.get("name:nl") || feature.get("name");
  if (layer === "places" && typeof name === "string") {
    localStyles.places.getText()?.setText(name);
    return localStyles.places;
  }
  if (layer === "roads") {
    const major = ["highway", "major_road"].includes(feature.get("pmap:kind"));
    if (resolution > 16 && !major) return undefined;
    const line = major ? localStyles.highways : localStyles.roads;
    if (resolution <= 4 && typeof name === "string") {
      localStyles.roadName.getText()?.setText(name);
      return [line, localStyles.roadName];
    }
    return line;
  }
  if (
    layer === "earth" ||
    layer === "water" ||
    layer === "landuse" ||
    layer === "buildings" ||
    layer === "boundaries"
  )
    return localStyles[layer];
}

function project([longitude, latitude]: Coordinate, anchor: number) {
  const wrapped = longitude + 360 * Math.round((anchor - longitude) / 360);
  return fromLonLat([
    wrapped,
    Math.max(-85.051128, Math.min(85.051128, latitude)),
  ]);
}

type Props = {
  items: LocationItem[];
  localBasemap: boolean;
  selected: string | null;
  focus: { id: string } | null;
  initialPosition?: Coordinate;
  select: (id: string) => void;
  picker?: {
    save: (coordinate: Coordinate) => void;
    busy: boolean;
    label?: string;
    search?: { run: (coordinate: Coordinate) => void; busy: boolean; label: string };
  };
};

export default function LocationMap({
  items,
  localBasemap,
  selected,
  focus,
  initialPosition,
  select,
  picker,
}: Props) {
  const target = useRef<HTMLDivElement>(null);
  const selectRef = useRef(select);
  selectRef.current = select;
  const runtime = useRef<
    | {
        map: Map;
        overlay: VectorLayer<VectorSource>;
        extent: ReturnType<typeof createEmpty>;
      }
    | undefined
  >(undefined);
  const selectedRef = useRef(selected);
  const picking = picker != null;
  const [detail, setDetail] = useState<
    "loading" | "ready" | "overview" | "error"
  >(localBasemap ? "loading" : "overview");

  useEffect(() => {
    const anchor =
      initialPosition?.[0] ?? items.find((item) => item.shapes.length)?.shapes[0][0][0] ?? 0;
    if (!target.current) return;
    let active = true;
    const features = items.flatMap((item) =>
      item.shapes.map((shape) => {
        const positions = shape.map((point) => project(point, anchor));
        return new Feature({
          geometry:
            positions.length === 1
              ? new Point(positions[0])
              : new LineString(positions),
          location: item.id,
          kind: item.kind,
        });
      }),
    );
    const extent = createEmpty();
    for (const feature of features)
      extend(extent, feature.getGeometry()!.getExtent());

    const initialCenter = project(initialPosition ?? [anchor, 0], anchor);
    const view = new View({
      center: initialCenter,
      zoom: initialPosition ? 15 : 3,
      minZoom: 1,
      maxZoom: 19,
      multiWorld: true,
    });
    const overlay = new VectorLayer({
      source: new VectorSource({ features, wrapX: false }),
      style: (feature) =>
        (feature.get("location") === selectedRef.current
          ? selectedStyles
          : regularStyles)[feature.get("kind") as LocationKind],
    });
    const worldLayer = new VectorLayer({
      source: new VectorSource({
        features: new TopoJSON({ layers: ["countries"] }).readFeatures(world, {
          featureProjection: view.getProjection(),
        }),
      }),
      declutter: true,
      style(feature, resolution) {
        const name = feature.get("name");
        if (resolution < 18000 && typeof name === "string") {
          worldName.getText()?.setText(name);
          return [worldLand, worldName];
        }
        return worldLand;
      },
    });
    const map = new Map({
      target: target.current,
      view,
      layers: [worldLayer, overlay],
      interactions: interactions({
        mouseWheelZoom: false,
        altShiftDragRotate: false,
        pinchRotate: false,
      }),
      controls: [
        new Zoom({
          zoomInTipLabel: labels.locationZoomIn,
          zoomOutTipLabel: labels.locationZoomOut,
        }),
        new Attribution({ collapsible: false }),
        new ScaleLine(),
      ],
    });
    runtime.current = { map, overlay, extent };
    if (!initialPosition && !isEmpty(extent))
      view.fit(extent, { padding: [40, 35, 40, 35], maxZoom: 16 });
    map.on("singleclick", (event) => {
      if (picking) return;
      const id = map.forEachFeatureAtPixel(
        event.pixel,
        (feature) => feature.get("location"),
        {
          layerFilter: (layer) => layer === overlay,
          hitTolerance: 8,
        },
      );
      if (typeof id === "string") selectRef.current(id);
    });

    if (localBasemap) {
      const url = new URL(
        "/api/v1/location-history/basemap.pmtiles",
        window.location.origin,
      ).href;
      new PMTiles(url)
        .getHeader()
        .then((header) => {
          if (!active) return;
          if (header.tileType !== TileType.Mvt) {
            setDetail("error");
            return;
          }
          const source = new PMTilesVectorSource({
            url,
            attributions:
              '© <a href="https://www.openstreetmap.org/copyright" rel="noreferrer" target="_blank">OpenStreetMap</a>',
          });
          source.on("tileloaderror", () => {
            if (active) setDetail("error");
          });
          map.getLayers().insertAt(
            1,
            new VectorTileLayer({
              source,
              declutter: true,
              style: (feature, resolution) =>
                localStyle(feature as RenderFeature, resolution),
            }),
          );
          const bounds = [
            header.minLon,
            header.minLat,
            header.maxLon,
            header.maxLat,
          ];
          const center = view.getCenter();
          if (
            picking &&
            !initialPosition &&
            isEmpty(extent) &&
            !map.getView().getInteracting() &&
            view.getZoom() === 3 &&
            center?.[0] === initialCenter[0] &&
            center?.[1] === initialCenter[1] &&
            bounds.every(Number.isFinite) &&
            header.minLon < header.maxLon &&
            header.minLat < header.maxLat
          ) {
            view.fit(
              boundingExtent([
                fromLonLat([header.minLon, header.minLat]),
                fromLonLat([header.maxLon, header.maxLat]),
              ]),
              { padding: [40, 35, 40, 35], maxZoom: 16 },
            );
          }
          setDetail("ready");
        })
        .catch(() => {
          if (active) setDetail("error");
        });
    }
    return () => {
      active = false;
      runtime.current = undefined;
      map.dispose();
    };
  }, [items, localBasemap, picking, initialPosition]);

  useEffect(() => {
    selectedRef.current = selected;
    runtime.current?.overlay.changed();
  }, [selected]);

  useEffect(() => {
    if (!focus || !runtime.current) return;
    const { map, overlay } = runtime.current;
    const extent = createEmpty();
    for (const feature of overlay.getSource()?.getFeatures() ?? [])
      if (feature.get("location") === focus.id)
        extend(extent, feature.getGeometry()!.getExtent());
    if (!isEmpty(extent))
      map.getView().fit(extent, { padding: [48, 40, 48, 40], maxZoom: 16 });
  }, [focus, items]);

  function withCenter(action: (coordinate: Coordinate) => void) {
    const center = runtime.current?.map.getView().getCenter();
    if (!center) return;
    const [longitude, latitude] = toLonLat(center);
    action([longitude, latitude]);
  }

  return (
    <figure className="location-map">
      <div
        className={
          picking
            ? "location-map-canvas location-map-picker"
            : "location-map-canvas"
        }
        ref={target}
        tabIndex={0}
        role="region"
        aria-label={labels.locationMap}
      />
      <figcaption className="location-map-caption">
        <span>
          {detail === "error"
            ? labels.locationBasemapError
            : detail === "ready"
              ? labels.locationLocalBasemap
              : labels.locationOverview}
        </span>
        {picker ? (
          <>
            {picker.search && (
              <button type="button" className="subtle" disabled={picker.busy || picker.search.busy}
                onClick={() => picker.search && withCenter(picker.search.run)}>
                {picker.search.label}
              </button>
            )}
            <button type="button" disabled={picker.busy} onClick={() => withCenter(picker.save)}>
              {picker.label ?? labels.locationSaveMapCenter}
            </button>
          </>
        ) : (
          <button
            type="button"
            className="subtle"
            onClick={() => {
              if (runtime.current)
                runtime.current.map.getView().fit(runtime.current.extent, {
                  padding: [40, 35, 40, 35],
                  maxZoom: 16,
                });
            }}
          >
            {labels.locationFit}
          </button>
        )}
      </figcaption>
    </figure>
  );
}
