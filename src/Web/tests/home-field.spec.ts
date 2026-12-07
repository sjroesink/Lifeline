import { expect, test } from "./owner";
import labels from "../src/locales/nl.json" with { type: "json" };

test("the owner previews a thermostat field and schedules only the selected measurement", async ({ page }) => {
  const selections: unknown[] = [];
  await page.route("**/api/v1/connections/home-preview", async route => {
    const body = route.request().postDataJSON();
    expect(route.request().headers()["x-life-request"]).toBe("1");
    if (body.token === "proxy-fixture")
      return route.fulfill({ status: 400, json: { code: "homeAccessForbidden", error: "Upstream access denied." } });
    const main = !body.attribute;
    await route.fulfill({ json: {
      attributes: ["current_temperature", "temperature"],
      value: main ? "heat" : "19.25", unit: main ? "" : "°C",
    } });
  });
  await page.route("**/api/v1/connections", async route => {
    if (route.request().method() === "GET") return route.fulfill({ json: [] });
    selections.push(route.request().postDataJSON());
    await route.fulfill({ json: { id: "00000000-0000-4000-8000-000000000033" } });
  });
  await page.goto("/");
  await page.getByRole("button", { name: labels.settings, exact: true }).click();
  await page.getByText(labels.connectOtherSource, { exact: true }).click();
  const form = page.locator("form").filter({ has: page.getByLabel(labels.entityId, { exact: true }) });
  await form.getByLabel(labels.entityId).fill("climate.fixture");
  await form.getByLabel(labels.apiKeyOrToken).fill("proxy-fixture");
  await form.getByRole("button", { name: labels.homePreview }).click();
  await expect(form.getByRole("status")).toHaveText(labels.homeAccessForbidden);
  await form.getByLabel(labels.apiKeyOrToken).fill("synthetic-fixture");
  await form.getByRole("button", { name: labels.homePreview }).click();
  await expect(form.getByRole("status")).toHaveText("heat");
  const field = form.getByLabel(labels.homeField, { exact: false });
  await field.fill("current_temperature");
  await form.getByLabel(labels.homeUnitAttribute).fill("temperature_unit");
  await expect(form.getByRole("status")).toHaveCount(0);
  await form.getByRole("button", { name: labels.homePreview }).click();
  await expect(form.getByRole("status")).toHaveText("19.25 °C");
  await form.getByRole("button", { name: labels.connect, exact: true }).click();
  await expect.poll(() => selections.length).toBe(1);
  expect(selections[0]).toMatchObject({ entity: "climate.fixture", attribute: "current_temperature", unitAttribute: "temperature_unit" });
});

test("one saved Home Assistant token covers discovery, previews and two independently selected fields", async ({ page }) => {
  let stored = false;
  let tokenWrites = 0;
  const selections: Record<string, unknown>[] = [];
  await page.route("**/api/v1/home-assistant/account", async route => {
    if (route.request().method() === "GET") return route.fulfill({ json: { available: true, configured: stored } });
    expect(route.request().headers()["x-life-request"]).toBe("1");
    expect(route.request().postDataJSON()).toEqual({ token: "home-account-fixture" });
    stored = true;
    tokenWrites++;
    return route.fulfill({ status: 204 });
  });
  await page.route("**/api/v1/connections/discover", route => {
    expect(route.request().postDataJSON()).toEqual({ token: null });
    return route.fulfill({ json: [{ id: "climate.fixture", unit: null }] });
  });
  await page.route("**/api/v1/connections/home-preview", route => {
    const body = route.request().postDataJSON();
    expect(body.token).toBeNull();
    expect(body.entity).toBe("climate.fixture");
    return route.fulfill({ json: { attributes: ["current_temperature"], value: body.attribute ? "19.25" : "heat",
      unit: body.attribute ? "°C" : "" } });
  });
  await page.route("**/api/v1/connections", route => {
    if (route.request().method() === "GET") return route.fulfill({ json: [] });
    selections.push(route.request().postDataJSON());
    return route.fulfill({ json: { id: crypto.randomUUID() } });
  });
  async function openSettings() {
    await page.goto("/");
    await page.getByRole("button", { name: labels.settings, exact: true }).click();
  }
  await openSettings();
  await page.getByText(labels.homeAccount, { exact: true }).click();
  await page.getByLabel(labels.homeAccountToken).fill("home-account-fixture");
  await page.getByRole("button", { name: labels.homeSaveToken }).click();
  await expect(page.getByText(labels.homeAccountStored)).toBeVisible();
  await page.getByText(labels.connectOtherSource, { exact: true }).click();
  const form = page.locator("form").filter({ has: page.getByLabel(labels.entityId, { exact: true }) });
  await expect(form.getByLabel(labels.apiKeyOrToken)).toHaveCount(0);
  await form.getByRole("button", { name: labels.discoverEntities }).click();
  await expect(form.locator('datalist#entities option[value="climate.fixture"]')).toHaveCount(1);
  await form.getByLabel(labels.entityId).fill("climate.fixture");
  await form.getByRole("button", { name: labels.homePreview }).click();
  await expect(form.getByRole("status")).toHaveText("heat");
  await form.getByLabel(labels.name, { exact: true }).fill("Fixture thermostat mode");
  await form.getByRole("button", { name: labels.connect, exact: true }).click();
  await expect.poll(() => selections.length).toBe(1);
  await form.getByLabel(labels.homeField, { exact: false }).fill("current_temperature");
  await form.getByLabel(labels.homeUnitAttribute).fill("temperature_unit");
  await form.getByRole("button", { name: labels.homePreview }).click();
  await expect(form.getByRole("status")).toHaveText("19.25 °C");
  await form.getByLabel(labels.name, { exact: true }).fill("Fixture room temperature");
  await form.getByRole("button", { name: labels.connect, exact: true }).click();
  await expect.poll(() => selections.length).toBe(2);
  expect(selections[0]).toMatchObject({ entity: "climate.fixture", label: "Fixture thermostat mode" });
  expect(selections[0]).not.toHaveProperty("attribute");
  expect(selections[1]).toMatchObject({ entity: "climate.fixture", attribute: "current_temperature", unitAttribute: "temperature_unit" });
  expect(selections.every(selection => !("token" in selection))).toBe(true);
  expect(tokenWrites).toBe(1);
  await openSettings();
  await page.getByText(labels.homeAccount, { exact: true }).click();
  await expect(page.getByText(labels.homeAccountStored)).toBeVisible();
  await expect(page.getByLabel(labels.homeAccountToken)).toHaveCount(0);
});
