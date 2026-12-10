import type { Schemas } from "@/api/client";

export type ChatEvent = Schemas["ChatEvent"];
export type Message = Schemas["ChatMessageRecord"];
export type ToolCall = Schemas["ChatToolCall"];

/**
 * Reads a `text/event-stream` body one event at a time (`docs/api.md`, The
 * chat): `event: <type>` and `data: <ChatEvent JSON>`, events separated by a
 * blank line.
 *
 * <b>A chunk is not a line.</b> The network hands over whatever arrived, which
 * can end in the middle of a line, a JSON document or a `\r\n`, so what has not
 * been finished by a blank line waits in the buffer for the next chunk. A
 * trailing `\r` waits too, because the `\n` that turns it into one line break
 * rather than two may be the first byte of the next chunk.
 */
export async function readEvents(
  stream: ReadableStream<Uint8Array>,
  onEvent: (event: ChatEvent) => void,
): Promise<void> {
  const reader = stream.getReader();
  const decoder = new TextDecoder();
  let buffer = "";

  function drain(final: boolean) {
    let text = buffer;
    let held = "";

    if (!final && text.endsWith("\r")) {
      held = "\r";
      text = text.slice(0, -1);
    }

    text = text.replace(/\r\n?/g, "\n");
    const blocks = text.split("\n\n");
    const rest = final ? "" : (blocks.pop() ?? "");

    for (const block of blocks) {
      const event = parseBlock(block);
      if (event !== undefined) onEvent(event);
    }

    if (final && rest !== "") {
      const event = parseBlock(rest);
      if (event !== undefined) onEvent(event);
    }

    buffer = rest + held;
  }

  try {
    for (;;) {
      const { done, value } = await reader.read();
      if (done) break;
      buffer += decoder.decode(value, { stream: true });
      drain(false);
    }
    buffer += decoder.decode();
    drain(true);
  } finally {
    reader.releaseLock();
  }
}

function parseBlock(block: string): ChatEvent | undefined {
  let name: string | undefined;
  const data: string[] = [];

  for (const line of block.split("\n")) {
    if (line === "" || line.startsWith(":")) continue;
    const colon = line.indexOf(":");
    const field = colon === -1 ? line : line.slice(0, colon);
    let value = colon === -1 ? "" : line.slice(colon + 1);
    if (value.startsWith(" ")) value = value.slice(1);

    if (field === "event") name = value;
    else if (field === "data") data.push(value);
  }

  if (data.length === 0) return undefined;

  try {
    const parsed = JSON.parse(data.join("\n")) as Partial<ChatEvent>;
    const type = parsed.type ?? (name as ChatEvent["type"] | undefined);
    return type === undefined ? undefined : ({ ...parsed, type } as ChatEvent);
  } catch {
    return undefined;
  }
}

/** `capture_task` → "Capture task", the way a tool is named on the screen. */
export function humanize(name: string): string {
  const words = name.replace(/[._-]+/g, " ").replace(/([a-z])([A-Z])/g, "$1 $2").trim().toLowerCase();
  return words === "" ? name : words[0].toUpperCase() + words.slice(1);
}

/** How much of a tool's answer is shown before it is cut. */
const shown = 4000;

/** JSON as it reads best, and anything else as it came — cut where it is long. */
export function pretty(text: string | null | undefined): string {
  if (text === null || text === undefined || text.trim() === "") return "";
  let out = text;
  try {
    out = JSON.stringify(JSON.parse(text), null, 2);
  } catch {
    // Not JSON; shown as it came.
  }
  return out.length > shown ? `${out.slice(0, shown)}\n… (${out.length - shown} more characters)` : out;
}

/** The zone the owner is in, so "today" means their day (`TurnDraft.time_zone`). */
export function timeZone(): string | null {
  try {
    return Intl.DateTimeFormat().resolvedOptions().timeZone ?? null;
  } catch {
    return null;
  }
}
