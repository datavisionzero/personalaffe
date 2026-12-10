import { act, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, describe, expect, it, vi } from "vitest";

import { Chat } from "@/chat/Chat";
import { readEvents, type ChatEvent } from "@/chat/events";
import { anInstance, renderAt, theOwner } from "@/shared/anInstance";

const id = "0199f0c4-0000-7000-8000-00000000c0de";
const at = "2026-12-10T17:00:00.000000Z";

const assistant = {
  id: "0199f0c4-0000-7000-8000-0000000000a1",
  name: "Chat assistant",
  permissions: {
    scratchpad: "read_write",
    knowledge: "read_write",
    tasks: "read_write",
    files: "read",
    bookmarks: "read",
    long_term_memory: "read_write",
  },
  token_prefix: "pa_abcd",
  created_at: at,
  token_issued_at: at,
  last_used_at: null,
  revoked_at: null,
};

function status(overrides: Record<string, unknown> = {}) {
  return { body: { available: true, model: "a-model", assistant, ...overrides } };
}

const summary = { id, title: "What is due today?", created_at: at, updated_at: at };

function message(overrides: Record<string, unknown>) {
  return {
    id: crypto.randomUUID(),
    role: "assistant",
    content: null,
    tool_calls: [],
    tool_call_id: null,
    tool_name: null,
    failed: false,
    created_at: at,
    ...overrides,
  };
}

function sse(event: Record<string, unknown>): string {
  return `event: ${String(event.type)}\ndata: ${JSON.stringify(event)}\n\n`;
}

/** A body the test writes into while the screen reads it, chunk by chunk. */
function aStream() {
  let controller!: ReadableStreamDefaultController<Uint8Array>;
  const stream = new ReadableStream<Uint8Array>({ start: (c) => { controller = c; } });
  const encoder = new TextEncoder();
  return {
    stream,
    write: async (text: string) => {
      await act(async () => {
        controller.enqueue(encoder.encode(text));
        await new Promise((resolve) => setTimeout(resolve, 0));
      });
    },
    close: async () => {
      await act(async () => {
        controller.close();
        await new Promise((resolve) => setTimeout(resolve, 0));
      });
    },
  };
}

describe("the chat", () => {
  afterEach(() => vi.unstubAllGlobals());

  it("says calmly that this instance has no chat", async () => {
    anInstance({ "GET /api/chat": status({ available: false, model: null, assistant: null }) });

    renderAt("/chat", <Chat me={theOwner} />);

    expect(await screen.findByText("The chat is not configured on this instance.")).toBeInTheDocument();
    expect(screen.getByText("docs/chat.md")).toBeInTheDocument();
    expect(screen.queryByLabelText("Message the assistant")).not.toBeInTheDocument();
  });

  it("asks to connect the assistant before the first message, and then opens", async () => {
    const { asked } = anInstance({
      "GET /api/chat": [status({ assistant: null }), status()],
      "POST /api/chat/assistant": { status: 201, body: assistant },
      "GET /api/chat/conversations": { body: [] },
    });

    renderAt("/chat", <Chat me={theOwner} />);

    expect(await screen.findByRole("heading", { name: "Connect the assistant" })).toBeInTheDocument();
    expect(screen.getByText("Files, Bookmarks")).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Settings → Agent access" })).toHaveAttribute("href", "/settings/agents");

    await userEvent.click(screen.getByRole("button", { name: "Connect the assistant" }));

    expect(await screen.findByLabelText("Message the assistant")).toBeInTheDocument();
    expect(asked.some((request) => request.method === "POST" && request.path === "/api/chat/assistant")).toBe(true);
  });

  it("offers to connect again when the assistant's access was revoked", async () => {
    anInstance({ "GET /api/chat": status({ assistant: { ...assistant, revoked_at: at } }) });

    renderAt("/chat", <Chat me={theOwner} />);

    expect(await screen.findByRole("heading", { name: "The assistant was disconnected" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Connect it again" })).toBeInTheDocument();
  });

  it("starts a conversation on the first message and draws the answer as it streams", async () => {
    const body = aStream();
    const asking = message({
      role: "assistant",
      content: "Let me look.",
      tool_calls: [{ id: "call_1", name: "list_tasks", arguments: '{"due":"today"}' }],
    });
    const { asked } = anInstance({
      "GET /api/chat": status(),
      "GET /api/chat/conversations": { body: [] },
      "POST /api/chat/conversations": { status: 201, body: summary },
      [`GET /api/chat/conversations/${id}`]: { body: { ...summary, messages: [] } },
      [`POST /api/chat/conversations/${id}/turns`]: { raw: body.stream },
    });

    renderAt("/chat", <Chat me={theOwner} />);

    await userEvent.type(await screen.findByLabelText("Message the assistant"), "What is due today?{Enter}");

    await waitFor(() => expect(asked.some((request) => request.path.endsWith("/turns"))).toBe(true));
    const turn = asked.find((request) => request.path.endsWith("/turns"))!;
    expect(turn.body).toEqual({ content: "What is due today?", time_zone: expect.any(String) });
    expect(turn.headers.get("X-Personalaffe-CSRF")).toBe("1");
    expect(asked.find((request) => request.method === "POST" && request.path === "/api/chat/conversations")?.body)
      .toEqual({ title: null });

    // The owner's message echoed, then the answer in pieces — one of which
    // arrives split in the middle of its JSON.
    await body.write(sse({ type: "message", message: message({ role: "user", content: "What is due today?" }) }));
    await body.write('event: delta\ndata: {"type":"delta","te');
    await body.write('xt":"Let me"}\n\n' + sse({ type: "delta", text: " look." }));

    expect(await screen.findByText("Let me look.")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Stop" })).toBeInTheDocument();
    expect(screen.getAllByText("What is due today?").length).toBeGreaterThan(0);

    await body.write(sse({ type: "message", message: asking }));
    expect(await screen.findByRole("button", { name: "List tasks, running" })).toBeInTheDocument();

    await body.write(
      sse({
        type: "message",
        message: message({
          role: "tool",
          content: '{"data":[{"title":"Pay the rent"}],"etag":null}',
          tool_call_id: "call_1",
          tool_name: "list_tasks",
        }),
      }),
    );
    expect(await screen.findByRole("button", { name: "List tasks, done" })).toBeInTheDocument();

    await body.write(sse({ type: "delta", text: "You have **one**" }));
    await body.write(sse({ type: "message", message: message({ content: "You have **one** task due today." }) }));
    await body.write(sse({ type: "done" }));
    await body.close();

    expect(await screen.findByRole("button", { name: "Send" })).toBeInTheDocument();
    const log = screen.getByRole("log", { name: "Conversation" });
    expect(within(log).getByText("one").tagName).toBe("STRONG");
    expect(within(log).getAllByText("Let me look.")).toHaveLength(1);

    await userEvent.click(screen.getByRole("button", { name: "List tasks, done" }));
    expect(screen.getByText(/"due": "today"/)).toBeInTheDocument();
    expect(screen.getByText(/Pay the rent/)).toBeInTheDocument();
  });

  it("says where a turn stopped, and keeps what was stored", async () => {
    const stored = [
      message({ role: "user", content: "Remember that I like tea." }),
      message({ content: "Noted." }),
    ];
    anInstance({
      "GET /api/chat": status(),
      "GET /api/chat/conversations": { body: [summary] },
      [`GET /api/chat/conversations/${id}`]: { body: { ...summary, messages: stored } },
      [`POST /api/chat/conversations/${id}/turns`]: {
        raw:
          sse({ type: "message", message: message({ role: "user", content: "And coffee?" }) }) +
          sse({ type: "error", error: "The model did not answer in time. What was said so far is kept." }),
      },
    });

    renderAt(`/chat/${id}`, <Chat me={theOwner} />);

    expect(await screen.findByText("Noted.")).toBeInTheDocument();
    expect(screen.getByRole("heading", { name: "What is due today?" })).toBeInTheDocument();

    await userEvent.type(screen.getByLabelText("Message the assistant"), "And coffee?");
    await userEvent.click(screen.getByRole("button", { name: "Send" }));

    expect(await screen.findByRole("alert")).toHaveTextContent("The model did not answer in time.");
    expect(screen.getByText("And coffee?")).toBeInTheDocument();
    expect(screen.getByText("Remember that I like tea.")).toBeInTheDocument();
  });

  it("says why a turn was refused before it started, and gives the text back", async () => {
    anInstance({
      "GET /api/chat": status(),
      "GET /api/chat/conversations": { body: [summary] },
      [`GET /api/chat/conversations/${id}`]: { body: { ...summary, messages: [] } },
      [`POST /api/chat/conversations/${id}/turns`]: {
        status: 409,
        body: { type: "/problems/conflict", title: "conflict", status: 409, detail: "The assistant is still answering." },
      },
    });

    renderAt(`/chat/${id}`, <Chat me={theOwner} />);

    const box = await screen.findByLabelText("Message the assistant");
    await userEvent.type(box, "Hello{Enter}");

    expect(await screen.findByRole("alert")).toHaveTextContent("The assistant is still answering.");
    expect(box).toHaveValue("Hello");
  });
});

describe("reading server-sent events", () => {
  it("joins lines split across chunks and CRLF line ends", async () => {
    const encoder = new TextEncoder();
    const chunks = ['event: delta\r', '\ndata: {"type":"delta","text":"a"}\r\n\r', "\n", 'data: {"type":"done"}'];
    const stream = new ReadableStream<Uint8Array>({
      start(controller) {
        for (const chunk of chunks) controller.enqueue(encoder.encode(chunk));
        controller.close();
      },
    });
    const events: ChatEvent[] = [];

    await readEvents(stream, (event) => events.push(event));

    expect(events).toEqual([{ type: "delta", text: "a" }, { type: "done" }]);
  });
});
