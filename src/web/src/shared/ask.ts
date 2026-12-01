import { useCallback, useEffect, useRef, useState } from "react";

import { describe, type Problem } from "@/api/client";

/** What a screen knows about one thing it asked the instance for. */
export type Asked<T> =
  | { at: "asking" }
  | { at: "failed"; why: string }
  | { at: "known"; value: T };

type Answer<T> = { data?: T; error?: Problem; response: Response };

/** How often a screen asks again, in milliseconds, unless it says otherwise. */
export const refreshEvery = 15_000;

const asking = { at: "asking" } as const;

/**
 * One question a screen asks the instance about the address it is on, asked
 * again by itself while the screen is open.
 *
 * <b>The workspace has more than one writer.</b> The owner has a phone and a
 * desk, and agents write over the API at any time, so a screen that only ever
 * showed what was true when it was opened would be wrong most of the time it is
 * looked at. There is no push: one container, no `LISTEN`/`NOTIFY`, no
 * long-lived connection to keep alive through a reverse proxy — a question
 * asked again on a timer is the whole mechanism, and it costs one request every
 * {@link refreshEvery} against a workspace one person is using.
 *
 * Three rules make that bearable and non-destructive:
 *
 * - **A refresh is quiet.** The answer a screen is showing stays on the screen
 *   while the next one is on its way, and a refresh that fails leaves it
 *   standing and says so beside it. Only a change of address, or asking again
 *   on purpose, puts a screen back to "asking" — spinners that flash every
 *   fifteen seconds are how a refreshing screen becomes an unreadable one.
 * - **A hidden tab asks nothing.** Polling stops when the tab is hidden and one
 *   question is asked the moment it comes back, so a workspace left open for a
 *   day costs nothing and is up to date the moment it is looked at.
 * - **`hold` stops it dead.** A screen with unsaved edits holds its refresh:
 *   what somebody is typing is the newest version of it, and an answer arriving
 *   underneath is what would take it away.
 *
 * The address is the first argument and not a dependency of the second, because
 * it is the answer's own label: a screen that walks from one page to the next
 * would otherwise show the previous page's answer under the new address, and a
 * slow answer arriving after the walk would overwrite the right one.
 */
export function useAsk<T>(
  at: string | null,
  ask: (signal: AbortSignal) => Promise<Answer<T>>,
  options?: {
    /** Milliseconds between questions; `false` asks once and never again. */
    every?: number | false;
    /** While true, nothing is asked: the screen is holding unsaved work. */
    hold?: boolean;
  },
): {
  asked: Asked<T>;
  /** Ask again, showing that it is being asked — after a write, or on purpose. */
  again: () => void;
  /** Ask again quietly, keeping what is on the screen — what the timer does. */
  refresh: () => void;
  /** Whether the last quiet question failed while an older answer is still shown. */
  unanswered: boolean;
} {
  const [state, setState] = useState<{ at: string; asked: Asked<T> }>();
  // The round is what makes asking again an effect rather than a call.
  const [round, setRound] = useState(0);
  const [unanswered, setUnanswered] = useState(false);

  // The caller writes the request inline, so it is a new function on every
  // render; `at` and the round are what actually decide when to ask again.
  const request = useStable(ask);

  const every = options?.every ?? refreshEvery;
  const hold = options?.hold ?? false;

  const start = useRef<(poll?: boolean) => AbortController | undefined>(undefined);

  useEffect(() => {
    if (at === null) return;
    const address = at;
    let active: AbortController | undefined;

    function run(poll = false) {
      // A slow read can finish across timer ticks. A refresh after a write
      // must start a fresh read even if the previous one is still in flight.
      if (poll && active && !active.signal.aborted) return;
      active?.abort();
      const controller = new AbortController();
      active = controller;

      function failed(why: string) {
        setUnanswered(true);
        setState(current => current?.at === address && current.asked.at === "known"
          ? current
          : { at: address, asked: { at: "failed", why } });
      }

      void (async () => {
        try {
          const { data, error, response } = await request(controller.signal);
          if (controller.signal.aborted) return;
          if (data === undefined) {
            failed(describe(error, response.status));
          } else {
            setUnanswered(false);
            setState({ at: address, asked: { at: "known", value: data } });
          }
        } catch {
          if (!controller.signal.aborted) failed("The instance did not answer.");
        } finally {
          if (active === controller) active = undefined;
        }
      })();
      return controller;
    }

    start.current = run;
    run();
    return () => {
      active?.abort();
      start.current = undefined;
    };
  }, [at, request, round]);

  useEffect(() => {
    if (at === null || every === false || hold) {
      return;
    }

    // A hidden tab asks nothing, and asks once the moment it is looked at
    // again. `document` is consulted on each tick rather than subscribed to
    // alone, because a tab can be hidden and shown between two of them.
    let poll: AbortController | undefined;
    function onVisible() {
      if (document.visibilityState === "visible") {
        poll = start.current?.(true) ?? poll;
      }
    }

    const timer = setInterval(onVisible, every);

    document.addEventListener("visibilitychange", onVisible);

    return () => {
      poll?.abort();
      clearInterval(timer);
      document.removeEventListener("visibilitychange", onVisible);
    };
  }, [every, hold, at]);

  return {
    asked: state !== undefined && state.at === at ? state.asked : asking,
    again: useCallback(() => {
      // Asking on purpose does say so on the screen: what it replaces may have
      // been an answer, and leaving it standing while a new request runs would
      // show something that is no longer being claimed.
      setState(undefined);
      setRound((current) => current + 1);
    }, []),
    refresh: useCallback(() => { start.current?.(); }, []),
    unanswered: state?.at === at && unanswered,
  };
}

/**
 * The latest version of a callback behind a handle that never changes, so that
 * a request written inline at the call site is not a reason to ask again on
 * every render.
 */
function useStable<A extends unknown[], R>(callback: (...args: A) => R): (...args: A) => R {
  const latest = useRef(callback);

  useEffect(() => {
    latest.current = callback;
  });

  return useCallback((...args: A) => latest.current(...args), []);
}
