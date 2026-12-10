import { useCallback, useEffect, useRef, useState } from "react";

import { api } from "@/api/client";
import { refusal } from "@/session/useSession";
import { readEvents, timeZone, type ChatEvent, type Message } from "./events";

/** One turn in flight, or the last one, as far as this browser has heard it. */
export type Turn = {
  conversation: string;
  /** What the owner said, shown until the instance echoes it as stored. */
  said: string;
  echoed: boolean;
  /** Every message the instance stored during this turn, in the order it said so. */
  messages: Message[];
  /** The assistant's answer as it is being written, before it is stored. */
  draft: string;
  reasoning: string;
  error?: string;
  streaming: boolean;
  stopped: boolean;
};

export type Refused = { message: string; code?: string };

/**
 * Saying something and hearing the answer arrive (`POST …/turns`).
 *
 * It goes through the one API client with `parseAs: "stream"`, so the request
 * carries `X-Personalaffe-CSRF` and the same-origin cookie as every other write,
 * and a lock refusal reaches the door like any other. Only the body is read
 * differently: as server-sent events, one `ChatEvent` each.
 *
 * The turn is aborted when the screen goes away, and by `stop`. What the
 * instance stored before that stays stored.
 */
export function useTurn() {
  const [turn, setTurn] = useState<Turn>();
  const controller = useRef<AbortController>(undefined);

  useEffect(() => () => controller.current?.abort(), []);

  const stop = useCallback(() => controller.current?.abort(), []);

  const say = useCallback(async (conversation: string, text: string): Promise<Refused | undefined> => {
    controller.current?.abort();
    const mine = new AbortController();
    controller.current = mine;

    const update = (change: (current: Turn) => Turn) =>
      setTurn((current) => (current === undefined || controller.current !== mine ? current : change(current)));

    setTurn({
      conversation,
      said: text,
      echoed: false,
      messages: [],
      draft: "",
      reasoning: "",
      streaming: true,
      stopped: false,
    });

    try {
      const { data, error, response } = await api.POST("/api/chat/conversations/{id}/turns", {
        params: { path: { id: conversation } },
        body: { content: text, time_zone: timeZone() },
        parseAs: "stream",
        signal: mine.signal,
      });

      if (error !== undefined || !data) {
        if (controller.current === mine) setTurn(undefined);
        return error !== undefined
          ? refusal(error, response.status)
          : { message: "The instance answered without a stream." };
      }

      await readEvents(data, (event) => update((current) => apply(current, event)));
    } catch {
      if (mine.signal.aborted) {
        update((current) => ({ ...current, stopped: true }));
      } else {
        update((current) => ({
          ...current,
          error: "The connection to the instance broke off. What was stored is kept.",
        }));
      }
    } finally {
      update((current) => ({ ...current, streaming: false }));
    }

    return undefined;
  }, []);

  /** Forget the last turn, as when the conversation it belonged to is deleted. */
  const forget = useCallback(() => {
    controller.current?.abort();
    controller.current = undefined;
    setTurn(undefined);
  }, []);

  return { turn, say, stop, forget };
}

function apply(turn: Turn, event: ChatEvent): Turn {
  switch (event.type) {
    case "message": {
      const message = event.message;
      if (!message || turn.messages.some((one) => one.id === message.id)) return turn;
      const messages = [...turn.messages, message];
      if (message.role === "user") return { ...turn, messages, echoed: true };
      if (message.role === "assistant") return { ...turn, messages, draft: "", reasoning: "" };
      return { ...turn, messages };
    }
    case "delta":
      return { ...turn, draft: turn.draft + (event.text ?? "") };
    case "reasoning":
      return { ...turn, reasoning: turn.reasoning + (event.text ?? "") };
    case "error":
      return { ...turn, error: event.error ?? "The assistant stopped answering. What was stored is kept." };
    case "done":
      return { ...turn, streaming: false };
    default:
      return turn;
  }
}
