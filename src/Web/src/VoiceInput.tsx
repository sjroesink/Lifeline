import { useEffect, useRef, useState } from "react";
import { api } from "./data";
import labels from "./locales/nl.json";

const sampleRate = 16000;
const maxSeconds = 60;

// Decode at the requested rate before mixing the channels to mono PCM.
async function toWav(recording: Blob): Promise<Blob> {
  const decoder = new OfflineAudioContext(1, 1, sampleRate);
  const buffer = await decoder.decodeAudioData(await recording.arrayBuffer());
  const samples = Math.min(buffer.length, maxSeconds * sampleRate);
  const bytes = new ArrayBuffer(44 + samples * 2);
  const view = new DataView(bytes);
  const tag = (offset: number, value: string) => {
    new Uint8Array(bytes, offset, value.length).set(
      new TextEncoder().encode(value),
    );
  };
  tag(0, "RIFF");
  view.setUint32(4, bytes.byteLength - 8, true);
  tag(8, "WAVEfmt ");
  view.setUint32(16, 16, true);
  view.setUint16(20, 1, true);
  view.setUint16(22, 1, true);
  view.setUint32(24, sampleRate, true);
  view.setUint32(28, sampleRate * 2, true);
  view.setUint16(32, 2, true);
  view.setUint16(34, 16, true);
  tag(36, "data");
  view.setUint32(40, samples * 2, true);
  const channels = Array.from({ length: buffer.numberOfChannels }, (_, i) =>
    buffer.getChannelData(i),
  );
  for (let i = 0; i < samples; i++) {
    let value = 0;
    for (const channel of channels) value += channel[i];
    value = Math.max(-1, Math.min(1, value / channels.length));
    view.setInt16(
      44 + i * 2,
      Math.round(value * (value < 0 ? 32768 : 32767)),
      true,
    );
  }
  return new Blob([bytes], { type: "audio/wav" });
}

export function VoiceInput({
  onTranscript,
}: {
  onTranscript: (text: string) => void;
}) {
  const [available, setAvailable] = useState(false);
  const [phase, setPhase] = useState<
    "idle" | "starting" | "recording" | "decoding" | "ready" | "sending"
  >("idle");
  const [clip, setClip] = useState<{ wav: Blob; url: string } | null>(null);
  const [error, setError] = useState("");
  const recorder = useRef<MediaRecorder | null>(null);
  const request = useRef<AbortController | null>(null);
  const mounted = useRef(false);
  const timer = useRef(0);
  useEffect(() => {
    mounted.current = true;
    if (
      typeof navigator.mediaDevices?.getUserMedia === "function" &&
      typeof MediaRecorder !== "undefined" &&
      typeof OfflineAudioContext !== "undefined"
    )
      api<{ speech: boolean }>("/ai/providers")
        .then((p) => {
          if (mounted.current) setAvailable(p.speech);
        })
        .catch(() => {});
    return () => {
      mounted.current = false;
      window.clearTimeout(timer.current);
      request.current?.abort();
      const active = recorder.current;
      if (active?.state === "recording") active.stop();
      active?.stream.getTracks().forEach((track) => track.stop());
    };
  }, []);
  useEffect(
    () => () => {
      if (clip) URL.revokeObjectURL(clip.url);
    },
    [clip],
  );

  async function record() {
    setError("");
    setPhase("starting");
    let stream: MediaStream | undefined;
    try {
      stream = await navigator.mediaDevices.getUserMedia({ audio: true });
      if (!mounted.current) {
        stream.getTracks().forEach((track) => track.stop());
        return;
      }
      const active = new MediaRecorder(stream);
      recorder.current = active;
      const chunks: Blob[] = [];
      active.ondataavailable = (e) => {
        if (e.data.size) chunks.push(e.data);
      };
      active.onstop = async () => {
        active.stream.getTracks().forEach((track) => track.stop());
        window.clearTimeout(timer.current);
        if (!mounted.current) return;
        setPhase("decoding");
        try {
          const wav = await toWav(new Blob(chunks, { type: active.mimeType }));
          if (!mounted.current) return;
          setClip({ wav, url: URL.createObjectURL(wav) });
          setPhase("ready");
        } catch {
          if (mounted.current) {
            setError(labels.recordingFailed);
            setPhase("idle");
          }
        }
      };
      active.start();
      setPhase("recording");
      timer.current = window.setTimeout(() => {
        if (active.state === "recording") active.stop();
      }, maxSeconds * 1000);
    } catch {
      stream?.getTracks().forEach((track) => track.stop());
      if (mounted.current) {
        setError(labels.recordingFailed);
        setPhase("idle");
      }
    }
  }
  async function transcribe() {
    if (!clip) return;
    const controller = new AbortController();
    request.current = controller;
    setPhase("sending");
    setError("");
    try {
      const response = await fetch("/api/v1/ai/transcribe", {
        method: "POST",
        headers: { "X-Life-Request": "1", "Content-Type": "audio/wav" },
        body: clip.wav,
        signal: controller.signal,
      });
      if (!response.ok) throw new Error();
      const { text } = (await response.json()) as { text: string };
      if (!mounted.current) return;
      onTranscript(text);
      setClip(null);
      setPhase("idle");
    } catch {
      if (mounted.current) {
        setError(labels.transcriptionFailed);
        setPhase("ready");
      }
    }
  }
  if (!available) return null;
  return (
    <div>
      {phase === "idle" && (
        <button type="button" onClick={() => void record()}>
          {labels.recordVoice}
        </button>
      )}
      {phase === "recording" && (
        <button
          type="button"
          onClick={() => {
            if (recorder.current?.state === "recording")
              recorder.current.stop();
          }}
        >
          {labels.stopRecording}
        </button>
      )}
      {(phase === "starting" ||
        phase === "decoding" ||
        phase === "sending") && (
        <p role="status">
          {phase === "sending"
            ? labels.transcribing
            : labels.preparingRecording}
        </p>
      )}
      {clip && (
        <>
          <audio
            controls
            src={clip.url}
            aria-label={labels.listenToRecording}
          />
          <div className="actions">
            <button
              type="button"
              disabled={phase !== "ready"}
              onClick={() => void transcribe()}
            >
              {labels.transcribeLocally}
            </button>
            <button
              type="button"
              disabled={phase !== "ready"}
              onClick={() => {
                setClip(null);
                setPhase("idle");
                setError("");
              }}
            >
              {labels.discardRecording}
            </button>
          </div>
        </>
      )}
      {error && <p role="alert">{error}</p>}
    </div>
  );
}
