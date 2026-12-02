import { createHash } from "node:crypto";
import { readFile } from "node:fs/promises";
import { test, expect } from "@playwright/test";
import labels from "../src/locales/nl.json" with { type: "json" };

test.use({
  serviceWorkers: "block",
  actionTimeout: 8000,
  timezoneId: "America/Los_Angeles",
});

test("the owner reviews photo pixels and edits a meal before committing it", async ({
  page,
}) => {
  const sample = process.env.LIFE_TEST_VISION_SAMPLE;
  test.setTimeout(sample ? 210000 : 45000);
  const password = process.env.LIFE_TEST_PASSWORD;
  if (!password) throw new Error("Provide the isolated installation password.");
  const login = await page.request.post("/api/v1/login", {
    headers: { "X-Life-Request": "1" },
    data: { password },
  });
  expect(login.ok()).toBe(true);
  const startDay = "2016-04-04";
  const dayPath = "/api/v1/entries?day=" + startDay;
  const existing = (await (await page.request.get(dayPath)).json()) as {
    id: string;
  }[];
  const writes: string[] = [];
  page.on("request", (r) => {
    if (
      r.method() === "POST" &&
      /\/api\/v1\/(ai\/drafts(?:\/confirm)?|entries)$/.test(
        new URL(r.url()).pathname,
      )
    )
      writes.push(new URL(r.url()).pathname);
  });
  if (!sample) {
    await page.route("**/api/v1/ai/providers", (route) =>
      route.fulfill({ json: { localVision: true, externalVision: true } }),
    );
    await page.route("**/api/v1/ai/drafts/preview", (route) => {
      const request = route.request().postDataJSON();
      expect(request.photo.width).toBe(768);
      expect(request.photo.height).toBe(192);
      expect(Object.keys(request.photo).sort()).toEqual([
        "height",
        "rgb",
        "width",
      ]);
      expect(Buffer.from(request.photo.rgb, "base64").length).toBe(
        768 * 192 * 3,
      );
      return route.fulfill({
        json: {
          approval: "fixture",
          model: "fixture-vision",
          provider: request.provider,
          payload: "fixture payload",
        },
      });
    });
    await page.route("**/api/v1/ai/drafts", (route) =>
      route.fulfill({
        json: [
          {
            id: crypto.randomUUID(),
            type: "meal",
            typeVersion: 1,
            observedAt: null,
            fragment: "",
            values: {
              name: "Test meal",
              ingredients: [
                { name: "oats", grams: 45, portionOrigin: "estimated" },
              ],
            },
          },
        ],
      }),
    );
  }
  await page.goto("/");
  await page.getByRole("button", { name: labels.captureMealPhoto }).click();
  const dialog = page.getByRole("dialog");
  const file = dialog.getByLabel(labels.chooseMealPhoto);
  let bytes: Buffer;
  if (sample) {
    bytes = await readFile(sample);
    expect(createHash("sha256").update(bytes).digest("hex")).toBe(
      "cc02f8ca188b167c775a7101b5d767d1e71792cf762c33d6fa15a4599b5a8de7",
    );
  } else {
    const data = await page.evaluate(() => {
      const c = document.createElement("canvas");
      c.width = 1024;
      c.height = 256;
      const ctx = c.getContext("2d")!;
      ctx.fillStyle = "orange";
      ctx.fillRect(0, 0, c.width, c.height);
      return c.toDataURL("image/png").split(",")[1];
    });
    bytes = Buffer.from(data, "base64");
  }
  await file.setInputFiles({
    name: "private-filename.png",
    mimeType: "image/png",
    buffer: bytes,
  });
  await expect(dialog.getByAltText(labels.selectedMealImage)).toBeVisible();
  await expect(dialog.getByLabel(labels.processing)).toHaveValue("local");
  await dialog.getByRole("button", { name: labels.reviewRequest }).click();
  await expect(
    dialog.getByRole("button", { name: labels.sendRequest }),
  ).toBeVisible();
  if (!sample) {
    await dialog.getByLabel(labels.processing).selectOption("external");
    await expect(
      dialog.getByRole("button", { name: labels.sendRequest }),
    ).toHaveCount(0);
    await dialog.getByRole("button", { name: labels.reviewRequest }).click();
  }
  expect(writes).toEqual([]);
  const started = Date.now();
  const response = page.waitForResponse(
    (r) => r.url().endsWith("/api/v1/ai/drafts"),
    { timeout: 185000 },
  );
  await dialog.getByRole("button", { name: labels.sendRequest }).click();
  const drafts = await (await response).json();
  expect(drafts).toHaveLength(1);
  expect(drafts[0].type).toBe("meal");
  if (sample) {
    expect(JSON.stringify(drafts[0].values).toLowerCase()).toMatch(
      /koffie|coffee|cappuccino|espresso|latte/,
    );
    console.log(
      "Public coffee sample recognized in " +
        ((Date.now() - started) / 1000).toFixed(1) +
        " seconds.",
    );
  }
  expect(drafts[0].observedAt).toBeNull();
  expect(writes).toEqual(["/api/v1/ai/drafts"]);
  const types = await (await page.request.get("/api/v1/entry-types")).json();
  const fields = types.find((t: { key: string }) => t.key === "meal").fields;
  await dialog.getByLabel(labels.confirmTime).fill(startDay + "T12:15");
  await dialog
    .getByRole("textbox", {
      name: fields.find((f: { key: string }) => f.key === "name").label,
      exact: true,
    })
    .fill("Reviewed photo meal");
  const moment = fields.find((f: { key: string }) => f.key === "moment");
  await dialog
    .getByRole("combobox", { name: moment.label, exact: true })
    .selectOption(moment.options[0]);
  const keepPhoto = dialog.getByLabel(labels.keepMealImage);
  await expect(keepPhoto).not.toBeChecked();
  await keepPhoto.check();
  await dialog
    .getByRole("button", { name: labels.confirm + " 1 " + labels.entriesLower })
    .click();
  await expect(dialog).toHaveCount(0);
  const rows = await (await page.request.get(dayPath)).json();
  const added = rows.filter(
    (r: { id: string }) => !existing.some((e) => e.id === r.id),
  );
  expect(added).toHaveLength(1);
  expect(added[0].values.name).toBe("Reviewed photo meal");
  expect(added[0].inputMethod).toBe("photo-ai-confirmed");
  expect(added[0].hasPhoto).toBe(true);
  expect(added[0].zone).toBe("Europe/Amsterdam");
  expect(Date.parse(added[0].observedAt)).toBe(
    Date.parse(startDay + "T10:15:00Z"),
  );
  const attachment = await page.request.get(
    "/api/v1/entries/" + added[0].id + "/photo",
  );
  expect(attachment.headers()["content-type"]).toBe("image/bmp");
});
