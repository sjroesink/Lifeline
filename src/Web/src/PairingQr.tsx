import { useMemo } from "react";
import QRCode from "qrcode";

export function normalizeHttpsOrigin(raw: string): string | null {
  try {
    const url = new URL(raw.trim());
    if (url.protocol !== "https:" || !url.hostname || url.username || url.password || url.search || url.hash) {
      return null;
    }
    if (url.pathname !== "" && url.pathname !== "/") {
      return null;
    }
    return url.origin;
  } catch {
    return null;
  }
}

export function buildPairingUri(origin: string, code: string): string {
  const normalized = normalizeHttpsOrigin(origin);
  if (!normalized) throw new Error("Pairing QR requires an HTTPS origin.");
  const trimmedCode = code.trim();
  if (!trimmedCode) throw new Error("Pairing QR requires a non-empty code.");
  return `lifeline://pair?origin=${encodeURIComponent(normalized)}&code=${encodeURIComponent(trimmedCode)}`;
}

export function PairingQr({ value, label }: { value: string; label: string }) {
  const { path, size } = useMemo(() => {
    const qr = QRCode.create(value, { errorCorrectionLevel: "M" });
    const count = qr.modules.size;
    const margin = 4;
    const commands: string[] = [];
    for (let y = 0; y < count; y++) {
      for (let x = 0; x < count; x++) {
        if (qr.modules.get(y, x)) {
          commands.push(`M${x + margin},${y + margin}h1v1h-1z`);
        }
      }
    }
    return { path: commands.join(""), size: count + margin * 2 };
  }, [value]);

  return (
    <svg
      className="pairing-qr-svg"
      role="img"
      aria-label={label}
      viewBox={`0 0 ${size} ${size}`}
      shapeRendering="crispEdges"
    >
      <rect width={size} height={size} fill="#ffffff" />
      <path d={path} fill="#19392f" />
    </svg>
  );
}
