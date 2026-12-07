import { test, expect } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };

const hoursAndMinutes = (hours: number, minutes: number) =>
  labels.locationDurationHours.replace("{value}", String(hours)) + " " +
  labels.locationDurationMinutes.replace("{value}", String(minutes));
const googleSourceTimes = labels.locationGoogleSourceTimes.replace("{window}", "").trim();
const phoneSourceTimes = labels.locationPhoneSourceTimes.replace("{window}", "").trim();

test("a matching Google visit and phone stop share a group with independent map selections", async ({ page }) => {
  const day = "2003-01-19";
  const start = Date.parse(`${day}T08:00:00Z`);
  const googleId = "A".repeat(64);
  const phoneId = "fixture-phone-stop";
  await page.route("**/api/v1/location-history/day?*", (route) => {
    const requestedDay = new URL(route.request().url()).searchParams.get("day");
    if (requestedDay !== day) return route.continue();
    return route.fulfill({ json: {
      day, zone: "Europe/Amsterdam", canEraseGoogleRecords: true,
      google: [{ id: googleId, kind: "visit", placeName: "Fixture imported pier", startMs: start,
        endMs: start + 40 * 60_000, latitude: 52.1, longitude: 5.1 }],
      phoneActivity: [{ id: phoneId, kind: "stop", startMs: start + 5 * 60_000,
        endMs: start + 30 * 60_000, path: [{ latitude: 52.1002, longitude: 5.1 }] }],
      visitMatches: [{ googleVisitId: googleId, phoneStopId: phoneId }],
    } });
  });
  await page.goto("/");
  await page.getByRole("button", { name: labels.timeline, exact: true }).click();
  await page.getByLabel(labels.timelineDate).fill(day);
  const report = page.getByRole("region", { name: labels.locationTimeline });
  const group = report.getByRole("listitem").filter({ hasText: labels.locationMatchingVisits });
  const google = group.getByRole("button", { name: /Fixture imported pier/ });
  const phone = group.getByRole("button", { name: new RegExp(labels.locationPhoneStop) });
  const remove = report.getByRole("button", { name: labels.locationEraseGoogleRecord });
  await expect(google).toContainText("09:00");
  await expect(phone).toContainText("09:05");
  await google.click();
  await expect(google).toHaveAttribute("aria-pressed", "true");
  await expect(remove).toBeVisible();
  await report.getByRole("button", { name: labels.locationOtherSource }).click();
  await expect(phone).toHaveAttribute("aria-pressed", "true");
  await expect(google).toHaveAttribute("aria-pressed", "false");
  await expect(remove).toHaveCount(0);
});

test("the web timeline groups matched trips and switches between the original and observed evidence", async ({ page }) => {
  const day = "2003-01-20";
  const start = Date.parse(`${day}T08:00:00Z`);
  const end = start + 10 * 60_000;
  const googleId = "B".repeat(64);
  const phoneId = "fixture-phone-trip";
  await page.route("**/api/v1/location-history/day?*", (route) => {
    if (new URL(route.request().url()).searchParams.get("day") !== day) return route.continue();
    return route.fulfill({ json: {
      day, zone: "Europe/Amsterdam", canEraseGoogleRecords: true,
      google: [{ id: googleId, kind: "trip", category: "IN_TRAIN", startMs: start, endMs: end,
        latitude: 52.1, longitude: 5.1, endLatitude: 52.13, endLongitude: 5.1 }],
      phoneActivity: [{ id: phoneId, kind: "trip", startMs: start + 60_000, endMs: end - 60_000,
        path: [{ latitude: 52.1, longitude: 5.1 }, { latitude: 52.115, longitude: 5.102 }, { latitude: 52.13, longitude: 5.1 }] }],
      tripMatches: [{ googleTripId: googleId, phoneTripId: phoneId }],
    } });
  });
  await page.goto("/");
  await page.getByRole("button", { name: labels.timeline, exact: true }).click();
  await page.getByLabel(labels.timelineDate).fill(day);
  const report = page.getByRole("region", { name: labels.locationTimeline });
  const group = report.getByRole("listitem").filter({ hasText: labels.locationMatchingTrips });
  const google = group.getByRole("button", { name: new RegExp(labels.googleTravelModes.IN_TRAIN) });
  const phone = group.getByRole("button", { name: new RegExp(labels.locationPhoneTrip) });
  const otherSource = report.getByRole("button", { name: labels.locationOtherSource });
  await expect(google).toContainText("09:00");
  await expect(phone).toContainText("09:01");
  await google.click();
  await expect(google).toHaveAttribute("aria-pressed", "true");
  await expect(report.getByRole("button", { name: labels.locationEraseGoogleRecord })).toBeVisible();
  await otherSource.click();
  await expect(phone).toHaveAttribute("aria-pressed", "true");
  await expect(report.getByRole("button", { name: labels.locationEraseGoogleRecord })).toHaveCount(0);
  await otherSource.click();
  await expect(google).toHaveAttribute("aria-pressed", "true");
});

test("the Google preview compares variants and keeps the selected import policy", async ({ page }) => {
  const day = "2001-08-16";
  const fresh = "2001-08-18";
  const item = (date: string, name: string) => ({
    startTime: `${date}T08:30:00Z`,
    endTime: `${date}T09:30:00Z`,
    visit: { topCandidate: { name, placeLocation: { latLng: "51.9°, 5.2°" } } },
  });
  const headers = { "X-Life-Request": "1", "Content-Type": "application/json" };
  await page.goto("/");
  const base = "/api/v1/location-history/google/";
  const data = JSON.stringify({ semanticSegments: [item(day, "Fixture saved version")] });
  const seeded = await page.request.post(base + "preview", { headers, data });
  expect(seeded.ok()).toBe(true);
  const { digest } = await seeded.json();
  expect((await page.request.post(base + "import", {
    headers: { ...headers, "If-Match": `"${digest}"` }, data,
  })).ok()).toBe(true);

  await page.getByRole("button", { name: labels.settings, exact: true }).click();
  const panel = page.getByRole("region", { name: labels.googleTimelineImport });
  await panel.getByText(labels.googleExportAndImport).click();
  await panel.getByLabel(labels.googleExportFile).setInputFiles({
    name: "Timeline.json",
    mimeType: "application/json",
    buffer: Buffer.from(JSON.stringify({ semanticSegments: [
      item(day, "Fixture alternative version"), item(fresh, "Fixture independent visit"),
    ] })),
  });
  await panel.getByRole("button", { name: labels.googlePreview }).click();
  await panel.getByText(labels.googleReviewConflicts, { exact: true }).click();
  await expect(panel.getByText("Fixture saved version", { exact: true })).toBeVisible();
  await expect(panel.getByText("Fixture alternative version", { exact: true })).toBeVisible();
  const choice = panel.getByRole("checkbox", { name: labels.googleIncludeConflicts });
  const newCount = panel.getByText(labels.googleNewCount, { exact: true }).locator("..").locator("dd");
  await expect(choice).not.toBeChecked();
  await expect(newCount).toHaveText("1");
  await choice.check();
  await expect(newCount).toHaveText("2");
  await choice.uncheck();
  await panel.getByRole("button", { name: labels.googleConfirm }).click();
  await expect(panel.getByText(labels.googleConflictsSkipped).locator("..").locator("dd")).toHaveText("1");
  await panel.getByRole("button", { name: labels.googleOpenFirstDay }).click();
  await expect(page.getByLabel(labels.timelineDate)).toHaveValue(fresh);
  const existing = await page.request.get(base + `day?day=${day}`);
  expect((await existing.json()).records.map((record: { placeName: string }) => record.placeName)).toEqual(["Fixture saved version"]);
});

test("the Google preview shows gaps and opens the first day with new records", async ({ page }) => {
  const first = "2001-08-03";
  const fresh = "2001-08-08";
  const item = (day: string, name: string) => ({
    startTime: `${day}T08:30:00Z`,
    endTime: `${day}T09:30:00Z`,
    visit: { topCandidate: { name, placeLocation: { latLng: "51.9°, 5.2°" } } },
  });
  const existing = item(first, "Fixture earlier visit");
  const headers = { "X-Life-Request": "1", "Content-Type": "application/json" };
  await page.goto("/");
  const base = "/api/v1/location-history/google/";
  const seed = JSON.stringify({ semanticSegments: [existing, item(first, "Fixture remaining visit")] });
  const previous = await page.request.post(base + "preview", { headers, data: seed });
  expect(previous.ok()).toBe(true);
  const { digest } = await previous.json();
  const seeded = await page.request.post(base + "import", { headers: { ...headers, "If-Match": `"${digest}"` }, data: seed });
  expect(seeded.ok()).toBe(true);

  await page.getByRole("button", { name: labels.settings, exact: true }).click();
  const panel = page.getByRole("region", { name: labels.googleTimelineImport });
  await panel.getByText(labels.googleExportAndImport).click();
  await panel.getByLabel(labels.googleExportFile).setInputFiles({
    name: "Timeline.json",
    mimeType: "application/json",
    buffer: Buffer.from(JSON.stringify({ semanticSegments: [existing, item(fresh, "Fixture newly added place")] })),
  });
  await panel.getByRole("button", { name: labels.googlePreview }).click();
  await panel.getByText(labels.googleCoverageSummary.replace("{recorded}", "2").replace("{total}", "6")).click();
  await expect(panel.getByRole("list", { name: labels.googleCoverageGaps })).toContainText("2001-08-04 – 2001-08-07");
  await expect(panel.getByRole("row", { name: "2001 2 1 1 0" })).toBeVisible();
  await panel.getByRole("button", { name: labels.googleConfirm }).click();
  await panel.getByRole("button", { name: labels.googleOpenFirstDay }).click();
  await expect(page.getByLabel(labels.timelineDate)).toHaveValue(fresh);
  await expect(page.getByRole("region", { name: labels.locationTimeline }).getByRole("button", {
    name: /Fixture newly added place/,
  })).toBeVisible();
  const navigation = page.getByRole("navigation", { name: labels.locationRecordedDays });
  await navigation.getByRole("button", { name: /Vorige met gegevens/ }).click();
  await expect(page.getByLabel(labels.timelineDate)).toHaveValue(first);
  await expect(page.getByRole("button", { name: /Fixture earlier visit/ })).toBeVisible();
  await navigation.getByRole("button", { name: /Volgende met gegevens/ }).click();
  await expect(page.getByLabel(labels.timelineDate)).toHaveValue(fresh);
  const mapVisit = page.getByRole("button", { name: /Fixture newly added place/ });
  await mapVisit.click();
  const search = page.locator(".location-search").filter({ has: page.getByText(labels.locationSearch, { exact: true }) });
  await search.getByText(labels.locationSearch, { exact: true }).click();
  await search.getByRole("checkbox", { name: labels.locationSearchNearPin }).check();
  await search.getByRole("button", { name: labels.locationSearchSubmit }).click();
  await search.getByRole("button", { name: /Fixture earlier visit/ }).click();
  await expect(page.getByLabel(labels.timelineDate)).toHaveValue(first);
  await expect(page.locator(".location-selection")).toContainText("Fixture earlier visit");
  await page.getByRole("button", { name: labels.locationEraseGoogleRecord }).click();
  const confirmation = page.getByRole("region", { name: labels.locationEraseGoogleRecord });
  await expect(confirmation).toContainText("Fixture earlier visit");
  await confirmation.getByRole("button", { name: labels.locationGoogleEraseConfirm }).click();
  await expect(page.getByRole("button", { name: /Fixture earlier visit/ })).toHaveCount(0);
  await expect(page.getByRole("button", { name: /Fixture remaining visit/ })).toBeVisible();
  const replay = await page.request.post(base + "preview", { headers, data: seed });
  expect(await replay.json()).toMatchObject({ excluded: 1, duplicates: 1, importable: 0 });
});

test("the owner adds, finds, edits and erases a missed visit on the map", async ({
  page,
}) => {
  const day = "2001-08-14";
  const name = "Fixture missed garden visit";
  await page.goto("/");
  await page
    .getByRole("button", { name: labels.timeline, exact: true })
    .click();
  await page.getByLabel(labels.timelineDate).fill(day);
  const report = page.getByRole("region", { name: labels.locationTimeline });
  await report
    .getByRole("button", { name: labels.locationAddManualVisit })
    .click();
  const editor = report.getByRole("form", {
    name: labels.locationAddManualVisit,
  });
  await editor.getByLabel(labels.locationSearchName).fill(name);
  await editor.getByLabel(new RegExp(labels.locationArrivalTime)).fill("10:15");
  await editor
    .getByLabel(new RegExp(labels.locationDepartureTime))
    .fill("11:45");
  await editor
    .getByRole("button", { name: labels.locationSelectManualPin })
    .click();
  await editor.getByRole("button", { name: labels.save, exact: true }).click();
  const row = report
    .locator(".location-manual-visit")
    .getByRole("button", { name: new RegExp(name) });
  await expect(row).toContainText(labels.locationManualVisit);
  await expect(row).toContainText("10:15");
  await expect(row).toContainText(labels.locationStayDuration.replace("{duration}", hoursAndMinutes(1, 30)));
  await expect(row).toHaveAttribute("aria-pressed", "true");
  await report
    .getByRole("button", { name: labels.locationCalendar, exact: true })
    .click();
  await expect(
    report.getByRole("button", {
      name: `14 augustus 2001, ${labels.locationManualLocation}`,
    }),
  ).toBeVisible();
  await report
    .getByRole("button", { name: labels.locationEditManualVisit })
    .click();
  const edit = report.getByRole("form", {
    name: labels.locationEditManualVisit,
  });
  await edit.getByLabel(labels.locationSearchName).fill(name + " updated");
  await edit.getByLabel(new RegExp(labels.locationDepartureTime)).fill("");
  await edit.getByRole("button", { name: labels.save, exact: true }).click();
  await expect(row).toContainText("updated");
  await expect(row).toContainText(labels.locationDepartureUnknown);

  await page.getByLabel(labels.timelineDate).fill("2001-08-15");
  await report.getByText(labels.locationSearch, { exact: true }).click();
  await report.getByLabel(labels.locationSearchName).fill(name);
  await report
    .getByRole("button", { name: labels.locationSearchSubmit })
    .click();
  await report.getByRole("button", { name: new RegExp(name) }).click();
  await expect(page.getByLabel(labels.timelineDate)).toHaveValue(day);
  await expect(row).toHaveAttribute("aria-pressed", "true");

  await report
    .getByRole("button", { name: labels.locationEditManualVisit })
    .click();
  await expect(edit.getByLabel(new RegExp(labels.locationDepartureTime))).toHaveValue("");
  await edit
    .getByRole("button", { name: labels.locationDeleteManualVisit })
    .click();
  await expect(
    edit.getByText(labels.locationConfirmDeleteManualVisit),
  ).toBeVisible();
  await edit
    .getByRole("button", { name: labels.locationDeleteManualVisit })
    .click();
  await expect(report.getByText(labels.locationDayEmpty)).toBeVisible();
  await expect(row).toHaveCount(0);
});

test("the owner records, corrects and erases a missed trip with two map points", async ({ page }) => {
  const day = "2001-08-21";
  const name = "Fixture missed bicycle ride";
  await page.goto("/");
  await page.getByRole("button", { name: labels.timeline, exact: true }).click();
  await page.getByLabel(labels.timelineDate).fill(day);
  const report = page.getByRole("region", { name: labels.locationTimeline });
  await report.getByRole("button", { name: labels.locationAddManualTrip }).click();
  const editor = report.getByRole("form", { name: labels.locationAddManualTrip });
  await editor.getByLabel(labels.locationManualTripName).fill(name);
  await editor.getByLabel(new RegExp(labels.locationManualTripStartTime)).fill("10:15");
  await editor.getByLabel(new RegExp(labels.locationManualTripEndTime)).fill("11:45");
  await editor.getByLabel(labels.locationManualTripMode).selectOption("CYCLING");
  await editor.getByRole("button", { name: labels.locationManualTripUseStart }).click();
  const map = editor.getByRole("region", { name: labels.locationMap });
  const bounds = (await map.boundingBox())!;
  await page.mouse.move(bounds.x + bounds.width / 2, bounds.y + bounds.height / 2);
  await page.mouse.down();
  await page.mouse.move(bounds.x + bounds.width / 2 - 60, bounds.y + bounds.height / 2, { steps: 8 });
  await page.mouse.up();
  await editor.getByRole("button", { name: labels.locationManualTripUseEnd }).click();
  const request = page.waitForRequest("**/api/v1/location-history/manual-trips");
  await editor.getByRole("button", { name: labels.save, exact: true }).click();
  const trip = (await request).postDataJSON();
  expect(trip.longitude).not.toBe(trip.endLongitude);
  const row = report.locator(".location-manual-trip").getByRole("button", { name: new RegExp(name) });
  await expect(row).toContainText(labels.locationManualTripEndpoints);
  await expect(row).toContainText(labels.locationModeOptions.CYCLING);
  await expect(row).toHaveAttribute("aria-pressed", "true");

  await report.getByRole("button", { name: labels.locationEditManualTrip }).click();
  const edit = report.getByRole("form", { name: labels.locationEditManualTrip });
  await edit.getByLabel(labels.locationManualTripName).fill(name + " corrected");
  await edit.getByRole("button", { name: labels.save, exact: true }).click();
  await expect(row).toContainText("corrected");
  await report.getByRole("button", { name: labels.locationEditManualTrip }).click();
  await edit.getByRole("button", { name: labels.locationDeleteManualTrip }).click();
  await expect(edit.getByText(labels.locationConfirmDeleteManualTrip)).toBeVisible();
  await edit.getByRole("button", { name: labels.locationDeleteManualTrip }).click();
  await expect(row).toHaveCount(0);
  await expect(report.getByText(labels.locationDayEmpty)).toBeVisible();
});

test("the owner searches imported and named trips and opens the retained day", async ({ page }) => {
  const railDay = "2004-10-31";
  const manualDay = "2001-08-23";
  const headers = { "X-Life-Request": "1", "Content-Type": "application/json" };
  await page.goto("/");
  const google = "/api/v1/location-history/google/";
  const data = JSON.stringify({ semanticSegments: [{
    startTime: railDay + "T02:15:00+02:00", endTime: railDay + "T02:15:00+01:00",
    activity: { start: { latLng: "51.9°, 5.2°" }, end: { latLng: "52°, 5.3°" }, topCandidate: { type: "IN_TRAIN" } },
  }] });
  const preview = await page.request.post(google + "preview", { headers, data });
  expect(preview.ok()).toBe(true);
  const { digest } = await preview.json();
  expect((await page.request.post(google + "import", { headers: { ...headers, "If-Match": `"${digest}"` }, data })).ok()).toBe(true);
  const manual = await page.request.post("/api/v1/location-history/manual-trips", { headers, data: {
    id: crypto.randomUUID(), name: "Fixture trip to the market", startMs: Date.parse(manualDay + "T12:00:00Z"),
    endMs: Date.parse(manualDay + "T13:00:00Z"), latitude: 51.9, longitude: 5.2, endLatitude: 52, endLongitude: 5.3, mode: "CYCLING",
  } });
  expect(manual.ok()).toBe(true);

  await page.getByRole("button", { name: labels.timeline, exact: true }).click();
  const date = page.getByLabel(labels.timelineDate);
  await date.fill("2001-08-24");
  const section = page.getByRole("region", { name: labels.locationTimeline });
  const trips = section.locator("details").filter({ has: page.getByText(labels.locationTripSearch, { exact: true }) });
  await trips.getByText(labels.locationTripSearch, { exact: true }).click();
  const form = trips.getByRole("form");
  await form.getByLabel(labels.locationTripSearchSource).selectOption("google");
  await form.getByLabel(labels.locationTripSearchMode).selectOption("IN_TRAIN");
  await form.getByLabel(labels.locationTripSearchFrom).fill(railDay);
  await form.getByLabel(labels.locationTripSearchTo).fill(railDay);
  await form.getByRole("button", { name: labels.locationSearchSubmit }).click();
  const train = trips.getByRole("button", { name: /Trein/ });
  await expect(train).toContainText(/02:15 GMT\+2.*02:15 GMT\+1/);
  await train.click();
  await expect(date).toHaveValue(railDay);
  await expect(section.locator(".location-google-trip button")).toHaveAttribute("aria-pressed", "true");

  await form.getByLabel(labels.locationTripSearchSource).selectOption("manual");
  await form.getByLabel(labels.locationTripSearchMode).selectOption("CYCLING");
  await form.getByLabel(labels.locationTripSearchFrom).fill(manualDay);
  await form.getByLabel(labels.locationTripSearchTo).fill(manualDay);
  await form.getByLabel(labels.locationTripSearchName).fill("market");
  await form.getByRole("button", { name: labels.locationSearchSubmit }).click();
  await trips.getByRole("button", { name: /Fixture trip to the market/ }).click();
  await expect(date).toHaveValue(manualDay);
  await expect(section.locator(".location-manual-trip button")).toHaveAttribute("aria-pressed", "true");

  const duration = section.locator("details").filter({ has: page.locator("summary", { hasText: labels.locationTravelSummary }) });
  await duration.locator("summary").click();
  const period = duration.getByRole("form");
  await period.getByLabel(labels.locationSearchFrom).fill("2004-10-29");
  await period.getByLabel(labels.locationSearchTo).fill(railDay);
  await period.getByLabel(labels.locationTripSearchMode).selectOption("IN_TRAIN");
  await period.getByRole("button", { name: labels.locationPlaceSummaryShow }).click();
  await expect(duration.getByText("1 uur per dag · 1 dag")).toBeVisible();
  await expect(duration.getByText(labels.locationTravelSummaryNoComparison)).toBeVisible();
  const railRow = duration.getByRole("row").filter({ hasText: /31 okt/ });
  await expect(railRow.getByRole("cell", { name: "1 uur", exact: true })).toBeVisible();
  await expect(duration.getByText(labels.locationCalendarEmpty)).toHaveCount(2);
  await period.getByLabel(labels.locationTripSearchMode).selectOption("WALKING");
  await expect(railRow.getByRole("cell", { name: "0 sec", exact: true })).toBeVisible();
  await railRow.getByRole("button").click();
  await expect(date).toHaveValue(railDay);
});

test("the period map opens an earlier overlapping visit and keeps unlocated visits accessible", async ({ page }) => {
  const first = "2005-09-11";
  const last = "2005-09-13";
  const headers = { "X-Life-Request": "1", "Content-Type": "application/json" };
  await page.goto("/");
  const google = "/api/v1/location-history/google/";
  const data = JSON.stringify({ semanticSegments: [
    { startTime: first + "T21:40:00Z", endTime: "2005-09-12T06:00:00Z", visit: {
      topCandidate: { name: "Fixture period earlier visit", placeLocation: { latLng: "51.4°, 5.4°" } },
    } },
    { startTime: last + "T11:00:00Z", endTime: last + "T11:20:00Z", visit: {
      topCandidate: { name: "Fixture period unlocated visit", placeId: "fixture-period-unlocated" },
    } },
  ] });
  const preview = await page.request.post(google + "preview", { headers, data });
  expect(preview.ok()).toBe(true);
  const { digest } = await preview.json();
  expect((await page.request.post(google + "import", { headers: { ...headers, "If-Match": `"${digest}"` }, data })).ok()).toBe(true);
  const recent = await page.request.post("/api/v1/location-history/manual-visits", { headers, data: {
    id: crypto.randomUUID(), name: "Fixture period later visit", startMs: Date.parse(last + "T09:00:00Z"),
    endMs: Date.parse(last + "T09:15:00Z"), latitude: 51.4, longitude: 5.4,
  } });
  expect(recent.ok()).toBe(true);
  await page.getByRole("button", { name: labels.timeline, exact: true }).click();
  const date = page.getByLabel(labels.timelineDate);
  await date.fill(last);
  const timeline = page.getByRole("region", { name: labels.locationTimeline });
  const panel = timeline.locator("details").filter({ has: page.locator("summary", { hasText: labels.locationVisitMap }) });
  await panel.locator("summary").first().click();
  const form = panel.getByRole("form", { name: labels.locationVisitMap });
  await form.getByLabel(labels.locationSearchFrom).fill(first);
  await form.getByLabel(labels.locationSearchTo).fill(last);
  await form.getByRole("button", { name: labels.locationPlaceSummaryShow }).click();
  const result = panel.getByRole("region", { name: labels.locationVisitMap });
  await expect(result.getByLabel(labels.locationVisitMapChoosePin).locator("option")).toHaveCount(2);
  await expect(result.locator("canvas").first()).toBeVisible();
  await result.getByText(labels.locationVisitMapUnmapped.replace("{count}", "1")).click();
  await expect(result.getByRole("button", { name: /Fixture period unlocated visit/ })).toBeVisible();
  await result.getByLabel(labels.locationVisitMapChoosePin).selectOption({ index: 1 });
  await expect(result.getByRole("button", { name: /Fixture period later visit/ })).toBeVisible();
  await result.getByRole("button", { name: /Fixture period earlier visit/ }).click();
  await expect(date).toHaveValue(first);
  await expect(timeline.locator(".location-selection")).toContainText("Fixture period earlier visit");
  await expect(panel).not.toHaveAttribute("open", "");
});

test("the owner moves the search pin freely and widens the radius", async ({ page }) => {
  const day = "2000-05-07";
  const otherDay = "2000-04-04";
  const visit = (date: string, name: string, longitude: number) => ({
    startTime: `${date}T08:30:00Z`, endTime: `${date}T09:30:00Z`,
    visit: { topCandidate: { name, placeLocation: { latLng: `51.9°, ${longitude}°` } } },
  });
  await page.goto("/");
  const base = "/api/v1/location-history/google/";
  const headers = { "X-Life-Request": "1", "Content-Type": "application/json" };
  const data = JSON.stringify({ semanticSegments: [
    visit(day, "Fixture map search origin", 5.2), visit(otherDay, "Fixture wider area visit", 5.208),
  ] });
  const preview = await page.request.post(base + "preview", { headers, data });
  expect(preview.ok()).toBe(true);
  const { digest } = await preview.json();
  expect((await page.request.post(base + "import", { headers: { ...headers, "If-Match": `"${digest}"` }, data })).ok()).toBe(true);

  await page.getByRole("button", { name: labels.timeline, exact: true }).click();
  await page.getByLabel(labels.timelineDate).fill(day);
  await page.getByRole("button", { name: /Fixture map search origin/ }).click();
  const search = page.locator(".location-search").filter({ has: page.getByText(labels.locationSearch, { exact: true }) });
  await search.getByText(labels.locationSearch, { exact: true }).click();
  await search.getByRole("button", { name: labels.locationSearchPickOnMap }).click();
  const picker = search.getByRole("region", { name: labels.locationSearchPickOnMap });
  const map = picker.getByRole("region", { name: labels.locationMap });
  await expect(map.locator("canvas").first()).toBeVisible();
  const bounds = (await map.boundingBox())!;
  await page.mouse.move(bounds.x + bounds.width / 2, bounds.y + bounds.height / 2);
  await page.mouse.down();
  await page.mouse.move(bounds.x + bounds.width / 2 - 56, bounds.y + bounds.height / 2, { steps: 8 });
  await page.mouse.up();
  await picker.getByRole("button", { name: labels.locationSearchUseMapPoint }).click();
  await search.getByLabel(labels.locationSearchRadius).selectOption("1000");
  const sent = page.waitForRequest((request) => new URL(request.url()).pathname === "/api/v1/location-history/search");
  await search.getByRole("button", { name: labels.locationSearchSubmit }).click();
  const { near } = (await sent).postDataJSON();
  expect(near.radiusMeters).toBe(1000);
  expect(near.longitude).toBeGreaterThan(5.2);
  await search.getByRole("button", { name: /Fixture wider area visit/ }).click();
  await expect(page.getByLabel(labels.timelineDate)).toHaveValue(otherDay);
  await page.getByLabel(labels.timelineDate).fill("2000-04-05");
  await expect(page.getByText(labels.locationDayEmpty, { exact: true })).toBeVisible();
  await search.getByRole("button", { name: labels.locationSearchChangeMapPoint }).click();
  await expect(picker.getByRole("region", { name: labels.locationMap })).toBeVisible();
});

test("the day map makes two unnamed stops, their trip and a measurement gap selectable where applicable", async ({
  page,
}) => {
  const day = "2003-10-24";
  const headers = { "X-Life-Request": "1" };
  await page.goto("/");
  const pairing = await page.request.post("/api/v1/mobile-devices/pairing", {
    headers,
    data: { label: "Fixture phone activity" },
  });
  expect(pairing.ok()).toBe(true);
  const { code } = await pairing.json();
  const paired = await page.request.post("/api/mobile/v1/pair", {
    headers,
    data: { code },
  });
  expect(paired.ok()).toBe(true);
  const { token } = await paired.json();
  const start = Date.parse(`${day}T08:30:00Z`);
  const sessionId = crypto.randomUUID();
  const installationKey = crypto.randomUUID().replaceAll("-", "").repeat(2);
  const samples = [
    [0, 52],
    [6, 52],
    [8, 52.004],
    [10, 52.009],
    [16, 52.009],
    [20, 52.015],
  ];
  const points = samples.map(([minute, latitude], index) => ({
    id: crypto.randomUUID(),
    sessionId,
    latitude,
    longitude: 5,
    observedAt: start + minute * 60_000,
    receivedAt: start + minute * 60_000,
    elapsedNanos: (minute + 1) * 60_000_000_000,
    accuracyMeters: 3,
    profile: "MOVING",
    intervalSeconds: 360,
    provider: "fixture",
    precisePermission: true,
    gapBefore: index === 5,
    zone: index <= 1 ? "Europe/London" : "Europe/Amsterdam",
    mock: false,
  }));
  const uploaded = await page.request.post("/api/mobile/v1/routes/batch", {
    headers: { ...headers, Authorization: `Bearer ${token}` },
    data: {
      requestId: crypto.randomUUID(),
      installationKey,
      points,
    },
  });
  expect(uploaded.ok()).toBe(true);
  const returnDay = "2003-10-28";
  const returnAt = Date.parse(`${returnDay}T08:30:00Z`);
  const returnSession = crypto.randomUUID();
  const returned = await page.request.post("/api/mobile/v1/routes/batch", {
    headers: { ...headers, Authorization: `Bearer ${token}` },
    data: {
      requestId: crypto.randomUUID(),
      installationKey,
      points: [[0, 52.013], [2, 52.009], [8, 52.009], [10, 52.013]].map(([minutes, latitude], index) => ({
        ...points[3],
        id: crypto.randomUUID(),
        sessionId: returnSession,
        latitude,
        observedAt: returnAt + minutes * 60_000,
        receivedAt: returnAt + minutes * 60_000,
        elapsedNanos: (minutes + 1) * 60_000_000_000,
        gapBefore: index === 0,
      })),
    },
  });
  expect(returned.ok()).toBe(true);

  await page
    .getByRole("button", { name: labels.timeline, exact: true })
    .click();
  await page.getByLabel(labels.timelineDate).fill(day);
  const report = page.getByRole("region", { name: labels.locationTimeline });
  await expect(
    report
      .getByRole("region", { name: labels.locationMap })
      .locator("canvas")
      .first(),
  ).toBeVisible();
  const stops = report.getByRole("button", {
    name: new RegExp(labels.locationPhoneStop),
  });
  await expect(stops).toHaveCount(2);
  await expect(stops.first()).toContainText(
    labels.locationPhoneObservedWindow.replace("{duration}", labels.locationDurationMinutes.replace("{value}", "6")),
  );
  await expect(stops.first()).toContainText(phoneSourceTimes);
  await expect(stops.first()).toContainText("09:30 UTC+01:00");
  await expect(stops.last()).not.toContainText(phoneSourceTimes);
  await expect(stops.last()).toContainText(/Aankomst tussen .*10:38.*10:40/);
  const trip = report.getByRole("button", {
    name: new RegExp(labels.locationEstimatedModes.CYCLING),
  });
  await trip.click();
  await expect(trip).toHaveAttribute("aria-pressed", "true");
  await report
    .getByText(labels.locationTravelEstimate, { exact: true })
    .click();
  await expect(
    report
      .locator("details")
      .filter({ hasText: labels.locationTravelEstimate })
      .getByRole("listitem"),
  ).toContainText(labels.locationEstimatedModes.CYCLING);
  await report.getByRole("button", { name: labels.locationEditMode }).click();
  await report.getByLabel(labels.locationTravelMode).selectOption("IN_TRAIN");
  await report
    .getByRole("button", { name: labels.locationCorrectionSave })
    .click();
  const correctedTrip = report.getByRole("button", {
    name: /Trein.*Handmatig gecorrigeerd/,
  });
  await expect(correctedTrip).toHaveAttribute("aria-pressed", "true");
  await expect(
    report
      .locator("details")
      .filter({ hasText: labels.locationTravelEstimate })
      .getByRole("listitem"),
  ).toContainText(labels.locationEstimatedModes.CYCLING);
  await stops.last().click();
  await expect(stops.last()).toHaveAttribute("aria-pressed", "true");
  await expect(correctedTrip).toHaveAttribute("aria-pressed", "false");
  const gap = report
    .getByRole("listitem")
    .filter({ hasText: labels.locationPhoneGap });
  await expect(gap).toContainText(/10:46.*10:50/);
  await expect(gap.getByRole("button")).toHaveCount(0);
  const place = "Fixture personal garden";
  await report.getByRole("button", { name: labels.locationNameVisit }).click();
  await report
    .getByRole("textbox", { name: labels.locationSearchName })
    .fill(place);
  await report
    .getByRole("checkbox", { name: labels.locationReuseVisitName })
    .check();
  const placeRadius = report.getByRole("spinbutton", { name: labels.locationSavedPlaceRadiusInput });
  await expect(placeRadius).toHaveValue("100");
  await placeRadius.fill("24");
  await expect(report.getByRole("button", { name: labels.locationVisitNameSave })).toBeDisabled();
  await placeRadius.fill("180");
  await report
    .getByRole("button", { name: labels.locationVisitNameSave })
    .click();
  await expect(
    report.locator("button.location-item-body[aria-pressed=true]"),
  ).toContainText(place);
  await page.getByLabel(labels.timelineDate).fill("2003-10-23");
  await report.getByText(labels.locationSearch, { exact: true }).click();
  await report
    .getByRole("searchbox", { name: labels.locationSearchName })
    .fill("personal garden");
  await report
    .getByRole("button", { name: labels.locationSearchSubmit, exact: true })
    .click();
  await report
    .locator(".location-search")
    .getByRole("button", { name: new RegExp(`${place} 24 okt`) })
    .click();
  await expect(page.getByLabel(labels.timelineDate)).toHaveValue(day);
  await expect(
    report.locator("button.location-item-body[aria-pressed=true]"),
  ).toContainText(place);
  await report.getByLabel(labels.locationSearchFrom).fill(returnDay);
  await report.getByLabel(labels.locationSearchTo).fill(returnDay);
  await report
    .getByRole("button", { name: labels.locationSearchSubmit, exact: true })
    .click();
  await report
    .locator(".location-search")
    .getByRole("button", { name: new RegExp(place) })
    .click();
  await expect(page.getByLabel(labels.timelineDate)).toHaveValue(returnDay);
  await expect(
    report.locator("button.location-item-body[aria-pressed=true]"),
  ).toContainText(labels.locationKnownPlace);
  const noisyDays = await page.request.post("/api/mobile/v1/routes/batch", {
    headers: { ...headers, Authorization: `Bearer ${token}` },
    data: {
      requestId: crypto.randomUUID(),
      installationKey,
      points: Array.from({ length: 25 }, (_, offset) => {
        const at = Date.UTC(2003, 10, offset + 1, 8, 30);
        return {
          ...points[3],
          id: crypto.randomUUID(),
          sessionId: crypto.randomUUID(),
          observedAt: at,
          receivedAt: at,
          gapBefore: true,
        };
      }),
    },
  });
  expect(noisyDays.ok()).toBe(true);
  await report.getByLabel(labels.locationSearchFrom).fill("");
  await report.getByLabel(labels.locationSearchTo).fill("");
  await report
    .getByRole("button", { name: labels.locationSearchSubmit, exact: true })
    .click();
  await expect(report.getByText(labels.locationSearchPartial)).toBeVisible();
  await expect(report.getByText(labels.locationSearchEmpty, { exact: true })).toHaveCount(0);
  await report.getByRole("button", { name: labels.locationSearchContinue }).click();
  await report
    .locator(".location-search")
    .getByRole("button", { name: new RegExp(`${place} 28 okt`) })
    .click();
  await expect(page.getByLabel(labels.timelineDate)).toHaveValue(returnDay);
  await expect(
    report.locator("button.location-item-body[aria-pressed=true]"),
  ).toContainText(labels.locationKnownPlace);
  await report
    .locator(".location-search")
    .getByRole("button", { name: new RegExp(`${place} 24 okt`) })
    .click();
  await expect(page.getByLabel(labels.timelineDate)).toHaveValue(day);
  const savedSearch = report.locator(".location-search");
  await savedSearch.getByRole("button", { name: labels.locationSavedPlaces }).click();
  await savedSearch.getByRole("region", { name: labels.locationSavedPlaces })
    .getByRole("button", { name: new RegExp(place) }).click();
  await expect(savedSearch.getByText(labels.locationSavedPlaceRadiusValue.replace("{meters}", "180"))).toBeVisible();
  await savedSearch.getByRole("button", { name: labels.locationPlaceSummary, exact: true }).click();
  const placeSummary = savedSearch.getByRole("region", { name: labels.locationPlaceSummary });
  await placeSummary.getByLabel(labels.locationSearchFrom).fill(day);
  await placeSummary.getByLabel(labels.locationSearchTo).fill(returnDay);
  await placeSummary.getByRole("button", { name: labels.locationPlaceSummaryShow }).click();
  const returnRow = placeSummary.getByRole("row").filter({ hasText: /28 okt/ });
  await expect(returnRow).toContainText(labels.locationPlaceSummaryEstimated);
  await expect(returnRow).toContainText(labels.locationDurationMinutes.replace("{value}", "6"));
  await expect(placeSummary.getByText(labels.locationPlaceSummaryDays.replace("{count}", "2"))).toBeVisible();
  await placeSummary.getByRole("button", { name: labels.locationRhythmTab }).click();
  const weekdays = placeSummary.getByRole("table", { name: labels.locationRhythmWeekdays });
  const tuesday = weekdays.getByRole("row").filter({ hasText: "dinsdag" });
  await expect(tuesday.getByRole("cell").first()).toContainText(labels.locationRhythmSparse);
  const daily = placeSummary.getByRole("table", { name: labels.locationRhythmDaily });
  const returnTransitions = daily.getByRole("row").filter({ hasText: /28 okt/ });
  await expect(returnTransitions.getByRole("button", { name: /Geschat.*09:30.*09:32/ })).toBeVisible();
  await returnTransitions.getByRole("button", { name: /Geschat.*09:38.*09:40/ }).click();
  await expect(page.getByLabel(labels.timelineDate)).toHaveValue(returnDay);
  await savedSearch.getByRole("button", { name: labels.locationPlaceSummary, exact: true }).click();
  await savedSearch.getByLabel(labels.locationSearchFrom).fill(returnDay);
  await savedSearch.getByLabel(labels.locationSearchTo).fill(returnDay);
  await savedSearch.getByRole("button", { name: labels.locationSearchSubmit, exact: true }).click();
  await savedSearch.getByRole("button", { name: new RegExp(`${place} 28 okt`) }).click();
  await expect(page.getByLabel(labels.timelineDate)).toHaveValue(returnDay);
  await savedSearch.getByRole("button", { name: labels.locationSavedPlaceOrigin }).click();
  await expect(page.getByLabel(labels.timelineDate)).toHaveValue(day);
  await report.getByRole("button", { name: labels.locationNameVisit }).click();
  await report
    .getByRole("button", { name: labels.locationVisitNameReset })
    .click();
  await expect(
    report.locator("button.location-item-body[aria-pressed=true]"),
  ).toContainText(labels.locationPhoneStop);
  await report.getByRole("button", { name: labels.locationEditTimes }).click();
  await report
    .getByLabel(new RegExp(labels.locationArrivalTime))
    .fill("2003-10-25T02:20");
  await report
    .getByLabel(new RegExp(labels.locationDepartureTime))
    .fill("2003-10-25T02:45");
  await report
    .getByRole("button", { name: labels.locationCorrectionSave })
    .click();
  await expect(page.getByLabel(labels.timelineDate)).toHaveValue("2003-10-25");
  const moved = report.locator("button.location-item-body[aria-pressed=true]");
  await expect(moved).toContainText(/02:20.*02:45/);
  await expect(moved).toContainText(/Oorspronkelijke tijden.*10:40/);
  await report
    .getByRole("button", { name: labels.locationEditPosition })
    .click();
  const editor = report.getByRole("region", {
    name: labels.locationEditPosition,
  });
  const picker = editor.getByRole("region", { name: labels.locationMap });
  await expect(picker.locator("canvas").first()).toBeVisible();
  await picker.scrollIntoViewIfNeeded();
  const mapBox = (await picker.boundingBox())!;
  await page.mouse.move(
    mapBox.x + mapBox.width / 2,
    mapBox.y + mapBox.height / 2,
  );
  await page.mouse.down();
  await page.mouse.move(
    mapBox.x + mapBox.width / 2 - 60,
    mapBox.y + mapBox.height / 2 + 35,
    { steps: 6 },
  );
  await page.mouse.up();
  const pinSaved = page.waitForResponse(
    (response) =>
      response.url().endsWith("/location-history/visit-position") &&
      response.ok(),
  );
  await editor
    .getByRole("button", { name: labels.locationSaveMapCenter })
    .click();
  const pin = (await (await pinSaved).json()).position;
  expect(pin.longitude).toBeGreaterThan(5);
  await expect(moved).toContainText(
    `${labels.locationOriginalPosition} · 52.00900, 5.00000`,
  );
  await expect(report.locator(".location-selection")).toContainText(
    `${pin.latitude.toFixed(5)}, ${pin.longitude.toFixed(5)}`,
  );
  await report
    .getByRole("button", { name: labels.locationEditPosition })
    .click();
  await editor
    .getByRole("button", { name: labels.locationRestorePosition })
    .click();
  await expect(moved).not.toContainText(labels.locationOriginalPosition);
  await report.getByRole("button", { name: labels.locationEditTimes }).click();
  await report
    .getByRole("button", { name: labels.locationCorrectionReset })
    .click();
  await expect(page.getByLabel(labels.timelineDate)).toHaveValue(day);
  await expect(moved).toContainText(/10:40.*10:46/);
});

test("the owner imports Google Timeline and selects it alongside a synced phone track on a private map", async ({
  page,
}) => {
  const day = "2003-10-26";
  const locationName = "Fixture railway station";
  const headers = { "X-Life-Request": "1" };
  const exportFile = {
    name: "Timeline.json",
    mimeType: "application/json",
    buffer: Buffer.from(
      JSON.stringify({
        semanticSegments: [
          {
            startTime: `${day}T02:10:00+02:00`,
            endTime: `${day}T02:25:00+01:00`,
            visit: {
              topCandidate: {
                name: locationName,
                placeLocation: { latLng: "43.7672134°, 11.2543435°" },
              },
            },
          },
          {
            startTime: `${day}T01:25:00Z`,
            endTime: `${day}T04:00:00+01:00`,
            activity: {
              distanceMeters: 3000,
              topCandidate: { type: "IN_TRAIN" },
            },
          },
        ],
      }),
    ),
  };
  await page.goto("/");
  const origin = new URL(page.url()).origin;
  const outgoing: string[] = [];
  const mapRanges = new Set<string>();
  page.on("response", (response) => {
    if (
      response.status() === 206 &&
      new URL(response.url()).pathname ===
        "/api/v1/location-history/basemap.pmtiles"
    )
      mapRanges.add(response.request().headers().range ?? "");
  });
  page.on("request", (request) => {
    if (new URL(request.url()).origin !== origin) outgoing.push(request.url());
  });
  const pairing = await page.request.post("/api/v1/mobile-devices/pairing", {
    headers,
    data: { label: "Fixture route phone" },
  });
  expect(pairing.ok()).toBe(true);
  const { code } = await pairing.json();
  const phone = await page.request.post("/api/mobile/v1/pair", {
    headers,
    data: { code },
  });
  expect(phone.ok()).toBe(true);
  const { token } = await phone.json();
  const when = Date.parse(`${day}T08:30:00Z`);
  const sessionId = crypto.randomUUID();
  const uploaded = await page.request.post("/api/mobile/v1/routes/batch", {
    headers: { ...headers, Authorization: `Bearer ${token}` },
    data: {
      requestId: crypto.randomUUID(),
      installationKey: crypto.randomUUID().replaceAll("-", "").repeat(2),
      points: [0, 1].map((index) => ({
        id: crypto.randomUUID(),
        sessionId,
        observedAt: when + index * 30_000,
        receivedAt: when + index * 30_000,
        elapsedNanos: 100 + index * 30_000_000_000,
        latitude: 43.7672134,
        longitude: 11.2543435 + index * 0.00005,
        accuracyMeters: 3,
        profile: "MOVING",
        intervalSeconds: 30,
        provider: "fixture",
        precisePermission: true,
        gapBefore: index === 0,
        zone: "Europe/Amsterdam",
        mock: false,
      })),
    },
  });
  expect(uploaded.ok()).toBe(true);
  const openImport = async () => {
    await page
      .getByRole("button", { name: labels.settings, exact: true })
      .click();
    const panel = page.getByRole("region", {
      name: labels.googleTimelineImport,
    });
    await panel.getByText(labels.googleExportAndImport).click();
    await expect(
      panel.getByText(labels.googleExportInstructions),
    ).toBeVisible();
    await panel.getByLabel(labels.googleExportFile).setInputFiles(exportFile);
    await panel.getByRole("button", { name: labels.googlePreview }).click();
    return panel;
  };
  let panel = await openImport();
  const confirmation = panel.getByRole("button", {
    name: labels.googleConfirm,
  });
  await expect(confirmation).toBeEnabled();
  const records = async () => {
    const response = await page.request.get(
      `/api/v1/location-history/google/day?day=${day}`,
    );
    expect(response.ok()).toBe(true);
    return (await response.json()).records;
  };
  await expect(await records()).toHaveLength(0);
  await confirmation.click();
  await expect(panel.getByRole("status")).toHaveText(labels.googleImportSaved);
  await panel.getByRole("button", { name: labels.googleOpenFirstDay }).click();
  await expect(page.getByLabel(labels.timelineDate)).toHaveValue(day);
  const report = page.getByRole("region", { name: labels.locationTimeline });
  const visit = report.getByRole("listitem").filter({ hasText: locationName });
  await expect(visit).toContainText("02:10 GMT+2");
  await expect(visit).toContainText("02:25 GMT+1");
  await expect(
    report
      .getByRole("listitem")
      .filter({ hasText: labels.googleTravelModes.IN_TRAIN }),
  ).toContainText("3 km");
  await expect(visit).toContainText(labels.locationStayDuration.replace("{duration}", hoursAndMinutes(1, 15)));
  await expect(visit).not.toContainText(googleSourceTimes);
  const trip = report.getByRole("listitem").filter({ hasText: labels.googleTravelModes.IN_TRAIN });
  await expect(trip).toContainText(labels.locationTripDuration.replace("{duration}", hoursAndMinutes(1, 35)));
  await expect(trip).toContainText(googleSourceTimes);
  await expect(trip).toContainText(/01:25 UTC .*04:00 UTC\+01:00/);
  const map = report.getByRole("region", { name: labels.locationMap });
  await expect(map.locator("canvas").first()).toBeVisible();
  if (process.env.LIFE_TEST_BASEMAP === "1") {
    await expect(report.getByText(labels.locationLocalBasemap)).toBeVisible();
    await expect(
      map.getByRole("link", { name: "OpenStreetMap" }),
    ).toBeVisible();
    await expect.poll(() => mapRanges.size).toBeGreaterThan(1);
  }
  await map.click();
  await expect(visit.getByRole("button")).toHaveAttribute(
    "aria-pressed",
    "true",
  );
  const phoneRoute = report.getByRole("button", {
    name: new RegExp(labels.locationPhoneTrack),
  });
  await expect(phoneRoute).toContainText("09:30:00 GMT+1");
  await phoneRoute.click();
  await expect(phoneRoute).toHaveAttribute("aria-pressed", "true");
  await visit.getByRole("button").click();
  await expect(visit.getByRole("button")).toHaveAttribute(
    "aria-pressed",
    "true",
  );
  await expect(phoneRoute).toHaveAttribute("aria-pressed", "false");
  await report
    .getByRole("button", { name: labels.locationCalendar, exact: true })
    .click();
  const calendar = report.getByRole("region", {
    name: labels.locationCalendar,
    exact: true,
  });
  const jointDay = new RegExp(
    `26 oktober 2003, ${labels.locationGoogle}, ${labels.locationCalendarPhone}`,
  );
  await expect(
    calendar.getByRole("button", { name: jointDay }),
  ).toHaveAttribute("aria-pressed", "true");
  await calendar
    .getByRole("button", { name: labels.locationCalendarNext })
    .click();
  await expect(
    calendar.getByRole("group", { name: "november 2003" }),
  ).toBeVisible();
  await expect(
    calendar.getByRole("button", {
      name: new RegExp(`26 november 2003, ${labels.locationCalendarEmpty}`),
    }),
  ).toBeVisible();
  await calendar
    .getByRole("button", { name: labels.locationCalendarPrevious })
    .click();
  await calendar
    .getByRole("button", {
      name: new RegExp(`27 oktober 2003, ${labels.locationCalendarEmpty}`),
    })
    .click();
  await expect(page.getByLabel(labels.timelineDate)).toHaveValue("2003-10-27");
  await expect(report.getByText(labels.locationDayEmpty)).toBeVisible();
  await report.getByText(labels.locationSearch, { exact: true }).click();
  await report.getByLabel(labels.locationSearchName).fill("RAILWAY station");
  await report.getByLabel(labels.locationSearchFrom).fill("2003-10-25");
  await report.getByLabel(labels.locationSearchTo).fill("2003-10-26");
  await report
    .getByRole("button", { name: labels.locationSearchSubmit, exact: true })
    .click();
  await report
    .locator(".location-search")
    .getByRole("button", { name: new RegExp(locationName) })
    .click();
  await expect(page.getByLabel(labels.timelineDate)).toHaveValue(day);
  await expect(
    report.locator(
      "div.location-item-body[aria-current=true], button.location-item-body[aria-pressed=true]",
    ),
  ).toContainText(locationName);
  await expect(map.locator("canvas").first()).toBeVisible();
  expect(outgoing).toEqual([]);
  panel = await openImport();
  await expect(
    panel.getByText(labels.googleDuplicates).locator("..").locator("dd"),
  ).toHaveText("2");
  await expect(
    panel.getByRole("button", { name: labels.googleConfirm }),
  ).toBeDisabled();
  await expect(await records()).toHaveLength(2);
  const erased = await page.request.post("/api/v1/routes/erase", {
    headers,
    data: { from: day, to: day },
  });
  expect(erased.ok()).toBe(true);
  await page
    .getByRole("button", { name: labels.timeline, exact: true })
    .click();
  await page.getByLabel(labels.timelineDate).fill(day);
  await report
    .getByRole("button", { name: labels.locationCalendar, exact: true })
    .click();
  await expect(
    calendar.getByRole("button", {
      name: new RegExp(`26 oktober 2003, ${labels.locationCalendarErased}`),
    }),
  ).toBeVisible();
  await expect(calendar.getByRole("button", { name: jointDay })).toHaveCount(0);
});

test("the owner previews a Takeout month and reads its route evidence by day", async ({
  page,
}) => {
  const day = "2003-10-25";
  await page.goto("/");
  await page
    .getByRole("button", { name: labels.settings, exact: true })
    .click();
  const panel = page.getByRole("region", { name: labels.googleTimelineImport });
  await panel.getByText(labels.googleExportAndImport).click();
  await expect(panel.getByText(labels.googleTakeoutInstructions)).toBeVisible();
  await panel.getByLabel(labels.googleExportFile).setInputFiles({
    name: "2003_OCTOBER.json",
    mimeType: "application/json",
    buffer: Buffer.from(
      JSON.stringify({
        timelineObjects: [
          {
            activitySegment: {
              duration: {
                startTimestamp: `${day}T08:30:00Z`,
                endTimestamp: `${day}T09:30:00Z`,
              },
              distance: 6200,
              activityType: "IN_BUS",
              waypointPath: {
                source: "INFERRED",
                waypoints: [
                  { latE7: 512000001, lngE7: 50000000 },
                  { latE7: 512010001, lngE7: 50010000 },
                ],
              },
            },
          },
        ],
      }),
    ),
  });
  await panel.getByRole("button", { name: labels.googlePreview }).click();
  await expect(
    panel.getByText(labels.googleImportFormats["takeout-semantic"]),
  ).toBeVisible();
  await expect(
    panel.getByText(labels.googleUntimedRoutes).locator("..").locator("dd"),
  ).toHaveText("1");
  await panel.getByRole("button", { name: labels.googleConfirm }).click();
  await panel.getByRole("button", { name: labels.googleOpenFirstDay }).click();
  const report = page.getByRole("region", { name: labels.locationTimeline });
  const trip = report
    .getByRole("listitem")
    .filter({ hasText: labels.googleTravelModes.IN_BUS });
  await expect(trip).toContainText(labels.googleUntimedRoute);
  await expect(trip).toContainText("6,2 km");
  await expect(
    report.getByText(/losse locatiemetingen op de kaart/),
  ).toHaveCount(0);
});
