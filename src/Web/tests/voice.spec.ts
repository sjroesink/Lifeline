import labels from "../src/locales/nl.json" with { type: "json" };
import { test, expect } from "@playwright/test";

test.use({
  launchOptions: {
    args: [
      "--disable-gpu",
      "--use-fake-device-for-media-stream",
      "--use-fake-ui-for-media-stream",
    ],
  },
  permissions: ["microphone"],
  serviceWorkers: "block",
});

test("a synthetic recording is reviewed before local transcription or draft generation", async ({
  page,
}) => {
  const password = process.env.LIFE_TEST_PASSWORD;
  if (!password)
    throw new Error(
      "Set LIFE_TEST_PASSWORD for an isolated test installation.",
    );
  let calls = 0;
  const writes: string[] = [];
  page.on("request", (r) => {
    if (
      r.method() === "POST" &&
      /\/api\/v1\/(entries|ai\/drafts)(\/|$)/.test(new URL(r.url()).pathname)
    )
      writes.push(r.url());
  });
  await page.route("**/api/v1/ai/providers", (route) =>
    route.fulfill({ json: { local: true, external: false, speech: true } }),
  );
  await page.route("**/api/v1/ai/transcribe", async (route) => {
    calls++;
    const wav = route.request().postDataBuffer()!;
    expect(wav.subarray(0, 4).toString()).toBe("RIFF");
    expect(wav.readUInt32LE(24)).toBe(16000);
    expect(wav.readUInt16LE(22)).toBe(1);
    expect(wav.readUInt32LE(40)).toBe(wav.length - 44);
    expect(wav.length).toBeGreaterThan(44);
    await route.fulfill({ json: { text: "Testopname" } });
  });
  const login = await page.request.post("/api/v1/login", {
    headers: { "X-Life-Request": "1" },
    data: { password },
  });
  expect(login.ok()).toBe(true);
  await page.goto("/");
  await page.getByRole("button", { name: labels.captureFromText }).click();
  await page.getByRole("button", { name: labels.recordVoice }).click();
  await expect(
    page.getByRole("button", { name: labels.stopRecording }),
  ).toBeVisible();
  // Give the fake microphone time to deliver audio frames.
  await page.waitForTimeout(650);
  await page.getByRole("button", { name: labels.stopRecording }).click();
  await expect(page.getByLabel(labels.listenToRecording)).toBeVisible();
  expect(calls).toBe(0);
  await page.getByRole("button", { name: labels.transcribeLocally }).click();
  await expect(page.getByLabel(labels.journalText)).toHaveValue("Testopname");
  await page.getByLabel(labels.journalText).fill("Gecorrigeerde testopname");
  expect(calls).toBe(1);
  expect(writes).toEqual([]);
});
