import labels from "./locales/nl.json";

type Pixels = { width: number; height: number; rgb: string };
export type MealPhoto = { pixels: Pixels; preview: string };

export async function readMealPhoto(file: File): Promise<MealPhoto> {
  if (
    !["image/jpeg", "image/png", "image/webp"].includes(file.type) ||
    file.size > 16 * 1024 * 1024
  )
    throw new Error(labels.photoFormats);
  const bitmap = await createImageBitmap(file).catch(() => {
    throw new Error(labels.photoFormats);
  });
  try {
    const scale = Math.min(1, 768 / Math.max(bitmap.width, bitmap.height));
    const canvas = document.createElement("canvas");
    const width = (canvas.width = Math.max(
      1,
      Math.round(bitmap.width * scale),
    ));
    const height = (canvas.height = Math.max(
      1,
      Math.round(bitmap.height * scale),
    ));
    const ctx = canvas.getContext("2d", { alpha: false });
    if (!ctx) throw new Error(labels.photoFormats);
    ctx.fillStyle = "white";
    ctx.fillRect(0, 0, width, height);
    ctx.drawImage(bitmap, 0, 0, width, height);
    const rgba = ctx.getImageData(0, 0, width, height).data;
    const rgb = new Uint8Array(width * height * 3);
    for (let i = 0, j = 0; i < rgba.length; i += 4) {
      rgb[j++] = rgba[i];
      rgb[j++] = rgba[i + 1];
      rgb[j++] = rgba[i + 2];
    }
    const chunks: string[] = [];
    for (let i = 0; i < rgb.length; i += 8192)
      chunks.push(String.fromCharCode(...rgb.subarray(i, i + 8192)));
    return {
      pixels: { width, height, rgb: btoa(chunks.join("")) },
      preview: canvas.toDataURL("image/png"),
    };
  } finally {
    bitmap.close();
  }
}
