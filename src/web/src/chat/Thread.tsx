import {
  CheckIcon,
  ChevronRightIcon,
  CircleSlashIcon,
  LoaderCircleIcon,
  TriangleAlertIcon,
  WrenchIcon,
  XIcon,
} from "lucide-react";
import { useId, useState } from "react";

import { cn } from "@/lib/utils";
import { Markdown } from "@/shared/Markdown";
import { humanize, pretty, type Message, type ToolCall } from "./events";
import type { Turn } from "./useTurn";

/**
 * Everything said in one conversation: what was stored, and — for the turn in
 * flight — what has arrived of it so far.
 *
 * A tool's answer is not drawn as a message of its own. It is folded into the
 * row of the call it answers, which is where somebody looks for it: one line
 * per call that says what was done and whether it worked, opened on request.
 */
export function Thread({ stored, turn }: { stored: Message[]; turn: Turn | undefined }) {
  const known = new Set(stored.map((message) => message.id));
  const messages = [...stored, ...(turn?.messages.filter((message) => !known.has(message.id)) ?? [])];

  const answers = new Map<string, Message>();
  const called = new Set<string>();
  for (const message of messages) {
    if (message.role === "tool" && message.tool_call_id) answers.set(message.tool_call_id, message);
    for (const call of message.tool_calls) called.add(call.id);
  }

  const streaming = turn?.streaming === true;
  const waiting = streaming && turn.draft === "" && turn.reasoning === "";

  return (
    <div
      role="log"
      aria-label="Conversation"
      aria-busy={streaming}
      className="flex flex-col gap-4"
    >
      {messages.map((message) => {
        if (message.role === "user") {
          return <Said key={message.id} text={message.content ?? ""} />;
        }

        if (message.role === "tool") {
          // An answer whose call is not in sight is still shown, rather than lost.
          return message.tool_call_id && called.has(message.tool_call_id) ? null : (
            <ToolRow
              key={message.id}
              call={{ id: message.tool_call_id ?? message.id, name: message.tool_name ?? "tool", arguments: "" }}
              answer={message}
              running={false}
            />
          );
        }

        return (
          <div key={message.id} className="flex flex-col gap-2">
            {message.content !== null && message.content.trim() !== "" && <Markdown>{message.content}</Markdown>}
            {message.tool_calls.length > 0 && (
              <ul className="flex flex-col gap-1.5" aria-label="Tools the assistant used">
                {message.tool_calls.map((call) => (
                  <li key={call.id}>
                    <ToolRow call={call} answer={answers.get(call.id)} running={streaming} />
                  </li>
                ))}
              </ul>
            )}
            {message.failed && (
              <p className="text-destructive flex items-center gap-1.5 text-xs">
                <TriangleAlertIcon aria-hidden className="size-3.5" />
                This answer did not complete.
              </p>
            )}
          </div>
        );
      })}

      {turn !== undefined && !turn.echoed && turn.said !== "" && <Said text={turn.said} pending />}

      {turn !== undefined && turn.reasoning !== "" && (streaming || turn.draft !== "") && (
        <Reasoning text={turn.reasoning} thinking={streaming && turn.draft === ""} />
      )}

      {turn !== undefined && turn.draft !== "" && (
        <div className={cn(!streaming && "opacity-70")}>
          <Markdown>{turn.draft}</Markdown>
        </div>
      )}

      {waiting && (
        <p role="status" className="text-muted-foreground flex items-center gap-2 text-sm">
          <span aria-hidden className="bg-brand size-2 animate-pulse rounded-full" />
          The assistant is answering…
        </p>
      )}

      {turn?.stopped && (
        <p role="status" className="text-muted-foreground text-xs">
          Stopped. What was stored before that is kept.
        </p>
      )}

      {turn?.error !== undefined && (
        <p role="alert" className="text-destructive flex items-start gap-1.5 text-sm">
          <TriangleAlertIcon aria-hidden className="mt-0.5 size-4 shrink-0" />
          {turn.error}
        </p>
      )}
    </div>
  );
}

function Said({ text, pending }: { text: string; pending?: boolean }) {
  return (
    <div className="flex justify-end">
      <p
        className={cn(
          "bg-muted max-w-[85%] rounded-2xl px-3.5 py-2 text-sm break-words whitespace-pre-wrap",
          pending && "opacity-70",
        )}
      >
        {text}
      </p>
    </div>
  );
}

function Reasoning({ text, thinking }: { text: string; thinking: boolean }) {
  return (
    <details className="text-muted-foreground group text-xs">
      <summary className="flex cursor-pointer list-none items-center gap-1.5 select-none">
        <ChevronRightIcon aria-hidden className="size-3.5 transition-transform group-open:rotate-90" />
        {thinking ? (
          <span className="flex items-center gap-1.5">
            Thinking
            <span aria-hidden className="bg-muted-foreground/60 size-1.5 animate-pulse rounded-full" />
          </span>
        ) : (
          "How it thought about it"
        )}
      </summary>
      <p className="mt-1 max-h-60 overflow-y-auto border-l-2 pl-3 whitespace-pre-wrap">{text}</p>
    </details>
  );
}

function ToolRow({ call, answer, running }: { call: ToolCall; answer: Message | undefined; running: boolean }) {
  const [open, setOpen] = useState(false);
  const details = useId();
  const name = humanize(call.name);

  const status = answer !== undefined ? (answer.failed ? "failed" : "done") : running ? "running" : "no answer";
  const Icon =
    status === "done" ? CheckIcon : status === "failed" ? XIcon : status === "running" ? LoaderCircleIcon : CircleSlashIcon;
  const args = pretty(call.arguments);
  const result = pretty(answer?.content);

  return (
    <div className="bg-muted/40 rounded-md border text-xs">
      <button
        type="button"
        aria-expanded={open}
        aria-controls={open ? details : undefined}
        aria-label={`${name}, ${status}`}
        onClick={() => setOpen((current) => !current)}
        className="hover:bg-muted flex min-h-8 w-full items-center gap-2 rounded-md px-2 py-1 text-left outline-none focus-visible:ring-2 focus-visible:ring-ring/50"
      >
        <WrenchIcon aria-hidden className="text-muted-foreground size-3.5 shrink-0" />
        <span className="truncate font-medium">{name}</span>
        <span
          className={cn(
            "text-muted-foreground flex items-center gap-1",
            status === "failed" && "text-destructive",
          )}
        >
          <Icon aria-hidden className={cn("size-3.5", status === "running" && "animate-spin")} />
          {status}
        </span>
        <span className="flex-1" />
        <ChevronRightIcon aria-hidden className={cn("text-muted-foreground size-3.5 transition-transform", open && "rotate-90")} />
      </button>
      {open && (
        <div id={details} className="flex flex-col gap-2 border-t p-2">
          {args !== "" && (
            <div>
              <p className="text-muted-foreground mb-1">Arguments</p>
              <pre className="bg-background max-h-60 overflow-auto rounded p-2 font-mono text-[0.7rem] whitespace-pre-wrap break-words">{args}</pre>
            </div>
          )}
          <div>
            <p className="text-muted-foreground mb-1">Result</p>
            {result !== "" ? (
              <pre className="bg-background max-h-60 overflow-auto rounded p-2 font-mono text-[0.7rem] whitespace-pre-wrap break-words">{result}</pre>
            ) : (
              <p className="text-muted-foreground">{status === "running" ? "Still working…" : "Nothing came back."}</p>
            )}
          </div>
        </div>
      )}
    </div>
  );
}
