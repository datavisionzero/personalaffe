import {
  BotIcon,
  EllipsisIcon,
  PanelLeftIcon,
  PencilIcon,
  PlusIcon,
  SendHorizontalIcon,
  SquareIcon,
  Trash2Icon,
} from "lucide-react";
import { useEffect, useId, useLayoutEffect, useRef, useState } from "react";
import { Link, useMatch, useNavigate } from "react-router";

import { api, type Schemas } from "@/api/client";
import { Button } from "@/components/ui/button";
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuTrigger,
} from "@/components/ui/dropdown-menu";
import { Input } from "@/components/ui/input";
import { Sheet, SheetContent, SheetHeader, SheetTitle, SheetTrigger } from "@/components/ui/sheet";
import { useIsMobile } from "@/hooks/use-mobile";
import { cn } from "@/lib/utils";
import { refusal, type Me } from "@/session/useSession";
import { useAsk, type Asked } from "@/shared/ask";
import { Refused } from "@/shared/Form";
import { Busy, Denied, Empty, Failed } from "@/shell/States";
import { Thread } from "./Thread";
import { useTurn } from "./useTurn";

type Status = Schemas["ChatStatusResponse"];
type Assistant = Schemas["AgentResponse"];
type Summary = Schemas["ConversationSummary"];

/**
 * The owner's private chat with the assistant (`docs/chat.md`).
 *
 * <b>Not an application.</b> It has no switch and no permission row: it is the
 * owner's alone, and the assistant reaches the workspace through an agent
 * access of its own, which Settings shows beside every other one. So this
 * screen answers three questions before it draws a conversation — whether the
 * instance has a chat at all, whether the assistant is connected, and whether
 * that access still stands.
 */
export function Chat({ me }: { me: Me }) {
  if (me.kind !== "owner") {
    return <Denied what="The chat" />;
  }

  return <OwnersChat />;
}

function OwnersChat() {
  const { asked, again, refresh } = useAsk("/api/chat", (signal) => api.GET("/api/chat", { signal }), {
    every: false,
  });

  if (asked.at === "asking") return <Busy title="Opening the chat…" />;
  if (asked.at === "failed") return <Failed why={asked.why} again={again} />;

  const status: Status = asked.value;

  if (!status.available) {
    return (
      <Empty title="The chat is not configured on this instance.">
        <p>
          Whoever runs this instance turns it on by giving it a token for a language model in{" "}
          <code className="font-mono text-xs">PERSONALAFFE_CHAT_TOKEN</code>. <code className="font-mono text-xs">docs/chat.md</code>{" "}
          says how. Everything else in the workspace works the same without it.
        </p>
      </Empty>
    );
  }

  if (status.assistant === null || status.assistant.revoked_at !== null) {
    return <Connect assistant={status.assistant} onConnected={refresh} />;
  }

  return <Room model={status.model} onAssistantChanged={refresh} />;
}

const defaults = [
  ["Scratchpad, Knowledge, Tasks, Long Term Memory", "read & write"],
  ["Files, Bookmarks", "read only"],
] as const;

/** The setup card: the assistant gets an agent access of its own before it says anything. */
function Connect({ assistant, onConnected }: { assistant: Assistant | null; onConnected: () => void }) {
  const [working, setWorking] = useState(false);
  const [refused, setRefused] = useState<string>();
  const revoked = assistant !== null && assistant.revoked_at !== null;

  async function connect() {
    setWorking(true);
    setRefused(undefined);
    try {
      const answer = await api.POST("/api/chat/assistant");
      if (answer.error) {
        const { message, code } = refusal(answer.error, answer.response.status);
        // Connected from another device in the meantime: what is true now is
        // what the screen should show.
        if (code === "conflict") onConnected();
        else setRefused(message);
        return;
      }
      onConnected();
    } catch {
      setRefused("The instance did not answer.");
    } finally {
      setWorking(false);
    }
  }

  return (
    <main className="page-frame items-center justify-center md:flex-1">
      <section className="flex w-full max-w-lg flex-col gap-4 rounded-xl border p-6">
        <div className="flex items-center gap-2">
          <BotIcon aria-hidden className="text-brand size-5" />
          <h1 className="text-lg font-semibold tracking-tight">
            {revoked ? "The assistant was disconnected" : "Connect the assistant"}
          </h1>
        </div>

        {revoked ? (
          <p className="text-muted-foreground text-sm text-balance">
            The assistant's agent access “{assistant.name}” was revoked on{" "}
            {new Date(assistant.revoked_at ?? "").toLocaleDateString()}, so it can no longer read or write
            anything here. Connecting it again gives it a new agent access with the default permissions.
            Your conversations are kept.
          </p>
        ) : (
          <p className="text-muted-foreground text-sm text-balance">
            The assistant uses your workspace — search, the Scratchpad, Knowledge, Tasks, Files, Bookmarks
            and Long Term Memory — through an agent access of its own, like any other agent you connect.
            It starts with these permissions:
          </p>
        )}

        <dl className="grid grid-cols-[1fr_auto] gap-x-4 gap-y-1 rounded-lg border p-3 text-sm">
          {defaults.map(([what, how]) => (
            <div key={what} className="contents">
              <dt>{what}</dt>
              <dd className="text-muted-foreground text-right">{how}</dd>
            </div>
          ))}
        </dl>

        <p className="text-muted-foreground text-sm">
          Change what it may do any time in{" "}
          <Link className="text-brand underline-offset-4 hover:underline" to="/settings/agents">
            Settings → Agent access
          </Link>
          .
        </p>

        <Refused>{refused}</Refused>

        <Button type="button" className="self-start" disabled={working} onClick={() => void connect()}>
          {working ? "Connecting…" : revoked ? "Connect it again" : "Connect the assistant"}
        </Button>
      </section>
    </main>
  );
}

/** The conversations beside the one open, and what is being said in it. */
function Room({ model, onAssistantChanged }: { model: string | null; onAssistantChanged: () => void }) {
  const match = useMatch("/chat/:id");
  const id = match?.params.id ?? null;
  const navigate = useNavigate();
  const mobile = useIsMobile();
  const { turn, say, stop, forget } = useTurn();
  const answering = turn?.streaming === true;

  // Nothing is read underneath a turn in flight: the stream is the newest
  // version of this conversation until it is over, and it is read again then.
  const list = useAsk(
    "/api/chat/conversations",
    (signal) => api.GET("/api/chat/conversations", { signal }),
    { hold: answering },
  );
  const record = useAsk(
    id === null ? null : `/api/chat/conversations/${id}`,
    (signal) => api.GET("/api/chat/conversations/{id}", { params: { path: { id: id ?? "" } }, signal }),
    { hold: answering },
  );

  const [text, setText] = useState("");
  // A refusal belongs to the conversation it was said in, and is not shown in another.
  const [refusedIn, setRefusedIn] = useState<{ at: string | null; why: string }>();
  const [starting, setStarting] = useState(false);
  const [listOpen, setListOpen] = useState(false);
  const [renaming, setRenaming] = useState<Summary>();
  const [removing, setRemoving] = useState<Summary>();

  const summaries = list.asked.at === "known" ? list.asked.value : [];
  const here = turn !== undefined && turn.conversation === id ? turn : undefined;
  const stored = record.asked.at === "known" ? record.asked.value.messages : [];
  const current: Summary | undefined =
    record.asked.at === "known" ? record.asked.value : summaries.find((one) => one.id === id);
  const title = id === null ? "New conversation" : titleOf(current);
  const refused = refusedIn !== undefined && refusedIn.at === id ? refusedIn.why : undefined;

  // Following the answer as it arrives, unless the owner scrolled up to read.
  const stuck = useRef(true);
  const end = useRef<HTMLDivElement>(null);

  useEffect(() => {
    function onScroll() {
      const page = document.documentElement;
      stuck.current = window.innerHeight + window.scrollY >= page.scrollHeight - 80;
    }
    window.addEventListener("scroll", onScroll, { passive: true });
    return () => window.removeEventListener("scroll", onScroll);
  }, []);

  useEffect(() => {
    stuck.current = true;
  }, [id]);

  useLayoutEffect(() => {
    if (stuck.current) end.current?.scrollIntoView({ block: "end" });
  }, [id, stored.length, here?.messages.length, here?.draft, here?.reasoning, here?.said, here?.error]);

  async function send() {
    const typed = text;
    const content = typed.trim();
    if (content === "" || answering || starting) return;

    const restore = () => setText((now) => (now === "" ? typed : now));
    setRefusedIn(undefined);
    setText("");

    let conversation = id;
    if (conversation === null) {
      // A fresh chat becomes a conversation when something is said in it, and
      // it takes its title from that first message.
      setStarting(true);
      try {
        const created = await api.POST("/api/chat/conversations", { body: { title: null } });
        if (created.error) {
          setRefusedIn({ at: null, why: refusal(created.error, created.response.status).message });
          restore();
          return;
        }
        conversation = created.data.id;
        void navigate(`/chat/${conversation}`);
      } catch {
        setRefusedIn({ at: null, why: "The instance did not answer." });
        restore();
        return;
      } finally {
        setStarting(false);
      }
    }

    stuck.current = true;
    const said = await say(conversation, content);

    if (said !== undefined) {
      setRefusedIn({ at: conversation, why: said.message });
      restore();
      // Revoked, disconnected or switched off since this screen asked: the
      // status says which, and draws the card that explains it.
      if (said.code === "conflict" || said.code === "disabled") onAssistantChanged();
    }

    list.refresh();
    record.refresh();
  }

  async function rename(conversation: Summary, to: string) {
    const answer = await api.PATCH("/api/chat/conversations/{id}", {
      params: { path: { id: conversation.id } },
      body: { title: to },
    });
    if (answer.error) return refusal(answer.error, answer.response.status).message;
    list.refresh();
    if (conversation.id === id) record.refresh();
    return undefined;
  }

  async function destroy(conversation: Summary) {
    if (turn?.conversation === conversation.id) forget();
    const answer = await api.DELETE("/api/chat/conversations/{id}", {
      params: { path: { id: conversation.id } },
    });
    if (answer.error) return refusal(answer.error, answer.response.status).message;
    if (conversation.id === id) void navigate("/chat");
    list.refresh();
    return undefined;
  }

  const conversations = (
    <ConversationList
      asked={list.asked}
      again={list.again}
      selected={id}
      onPicked={() => setListOpen(false)}
      onRename={setRenaming}
      onDelete={setRemoving}
    />
  );

  return (
    <div className="flex min-w-0 flex-1">
      {!mobile && (
        <aside
          aria-label="Conversations"
          className="sticky top-0 flex h-[calc(100svh-3rem)] w-64 shrink-0 flex-col border-r"
        >
          {conversations}
        </aside>
      )}

      <main className="flex min-w-0 flex-1 flex-col">
        <header className="flex min-h-12 items-center gap-2 border-b px-3 md:px-4">
          {mobile && (
            <Sheet open={listOpen} onOpenChange={setListOpen}>
              <SheetTrigger
                render={<Button variant="ghost" size="icon" aria-label="Conversations" />}
              >
                <PanelLeftIcon aria-hidden />
              </SheetTrigger>
              <SheetContent side="left" className="w-80 gap-0 p-0">
                <SheetHeader>
                  <SheetTitle>Conversations</SheetTitle>
                </SheetHeader>
                {conversations}
              </SheetContent>
            </Sheet>
          )}
          <h1 className="min-w-0 truncate text-base font-semibold">{title}</h1>
          <div className="flex-1" />
          {model !== null && (
            <span className="text-muted-foreground hidden truncate text-xs sm:inline" title="The model the assistant uses">
              {model}
            </span>
          )}
          {current !== undefined && (
            <ConversationActions conversation={current} onRename={setRenaming} onDelete={setRemoving} />
          )}
        </header>

        <div className="mx-auto flex w-full max-w-3xl flex-1 flex-col gap-4 px-4 py-6">
          {id === null ? (
            <Empty title="Ask the assistant.">
              It can search this workspace, read and write the Scratchpad, Knowledge pages and Tasks, look
              through Files and Bookmarks, and save what is worth keeping to Long Term Memory — as far as its
              agent access allows.
            </Empty>
          ) : record.asked.at === "failed" && here === undefined ? (
            <Failed why={record.asked.why} again={record.again} />
          ) : record.asked.at === "asking" && here === undefined ? (
            <Busy title="Reading the conversation…" />
          ) : stored.length === 0 && here === undefined ? (
            <Empty title="Nothing has been said here yet." />
          ) : (
            <Thread stored={stored} turn={here} />
          )}
        </div>

        <Composer
          text={text}
          onText={setText}
          onSend={() => void send()}
          onStop={stop}
          answering={answering}
          elsewhere={answering && turn?.conversation !== id}
          starting={starting}
          refused={refused}
        />
        <div ref={end} />
      </main>

      <RenameDialog conversation={renaming} onClose={() => setRenaming(undefined)} rename={rename} />
      <DeleteDialog conversation={removing} onClose={() => setRemoving(undefined)} destroy={destroy} />
    </div>
  );
}

function titleOf(conversation: Summary | undefined): string {
  const title = conversation?.title.trim() ?? "";
  return title === "" ? "Untitled conversation" : title;
}

function ConversationList({
  asked,
  again,
  selected,
  onPicked,
  onRename,
  onDelete,
}: {
  asked: Asked<Summary[]>;
  again: () => void;
  selected: string | null;
  onPicked: () => void;
  onRename: (conversation: Summary) => void;
  onDelete: (conversation: Summary) => void;
}) {
  return (
    <div className="flex min-h-0 flex-1 flex-col gap-2 p-2">
      <Button
        variant="outline"
        className="justify-start"
        render={<Link to="/chat" onClick={onPicked} />}
        nativeButton={false}
      >
        <PlusIcon aria-hidden />
        New conversation
      </Button>

      {asked.at === "asking" && (
        <p role="status" className="text-muted-foreground p-2 text-sm">
          Loading conversations…
        </p>
      )}

      {asked.at === "failed" && (
        <div className="flex flex-col items-start gap-2 p-2 text-sm">
          <p role="alert">{asked.why}</p>
          <Button variant="outline" size="sm" onClick={again}>
            Try again
          </Button>
        </div>
      )}

      {asked.at === "known" && asked.value.length === 0 && (
        <p className="text-muted-foreground p-2 text-sm">No conversations yet.</p>
      )}

      {asked.at === "known" && asked.value.length > 0 && (
        <nav aria-label="Conversations" className="min-h-0 flex-1 overflow-y-auto">
          <ul className="flex flex-col gap-0.5">
            {asked.value.map((conversation) => {
              const active = conversation.id === selected;
              return (
                <li
                  key={conversation.id}
                  className={cn(
                    "group hover:bg-accent flex items-center gap-1 rounded-md pr-1",
                    active && "bg-accent",
                  )}
                >
                  <Link
                    to={`/chat/${conversation.id}`}
                    aria-current={active ? "page" : undefined}
                    onClick={onPicked}
                    className="focus-visible:outline-ring flex min-h-11 min-w-0 flex-1 flex-col justify-center rounded-md px-2 py-1 focus-visible:outline-2 md:min-h-0"
                  >
                    <span className={cn("truncate text-sm", active && "font-medium")}>{titleOf(conversation)}</span>
                    <span className="text-muted-foreground text-xs">
                      {new Date(conversation.updated_at).toLocaleString(undefined, {
                        dateStyle: "medium",
                        timeStyle: "short",
                      })}
                    </span>
                  </Link>
                  <ConversationActions conversation={conversation} onRename={onRename} onDelete={onDelete} />
                </li>
              );
            })}
          </ul>
        </nav>
      )}
    </div>
  );
}

function ConversationActions({
  conversation,
  onRename,
  onDelete,
}: {
  conversation: Summary;
  onRename: (conversation: Summary) => void;
  onDelete: (conversation: Summary) => void;
}) {
  return (
    <DropdownMenu>
      <DropdownMenuTrigger
        render={
          <Button variant="ghost" size="icon-sm" aria-label={`Actions for “${titleOf(conversation)}”`} />
        }
      >
        <EllipsisIcon aria-hidden />
      </DropdownMenuTrigger>
      <DropdownMenuContent align="end" className="w-auto min-w-36">
        <DropdownMenuItem onClick={() => onRename(conversation)}>
          <PencilIcon aria-hidden />
          Rename
        </DropdownMenuItem>
        <DropdownMenuItem variant="destructive" onClick={() => onDelete(conversation)}>
          <Trash2Icon aria-hidden />
          Delete
        </DropdownMenuItem>
      </DropdownMenuContent>
    </DropdownMenu>
  );
}

function Composer({
  text,
  onText,
  onSend,
  onStop,
  answering,
  elsewhere,
  starting,
  refused,
}: {
  text: string;
  onText: (text: string) => void;
  onSend: () => void;
  onStop: () => void;
  answering: boolean;
  elsewhere: boolean;
  starting: boolean;
  refused: string | undefined;
}) {
  const box = useId();

  return (
    <form
      className="bg-background sticky bottom-0 border-t px-4 py-3 pb-[max(0.75rem,env(safe-area-inset-bottom))]"
      onSubmit={(event) => {
        event.preventDefault();
        onSend();
      }}
    >
      <div className="mx-auto flex max-w-3xl flex-col gap-2">
        <Refused>{refused}</Refused>
        {elsewhere && (
          <p role="status" className="text-muted-foreground text-xs">
            The assistant is still answering in another conversation.
          </p>
        )}
        <div className="flex items-end gap-2">
          <textarea
            id={box}
            name="message"
            aria-label="Message the assistant"
            value={text}
            rows={1}
            placeholder="Ask the assistant…"
            className="field-sizing-content max-h-48 min-h-10 w-full resize-none rounded-lg border border-input bg-transparent px-3 py-2 text-sm transition-colors outline-none focus-visible:border-ring focus-visible:ring-3 focus-visible:ring-ring/50 dark:bg-input/30"
            onChange={(event) => onText(event.target.value)}
            onKeyDown={(event) => {
              if (event.key === "Enter" && !event.shiftKey && !event.nativeEvent.isComposing) {
                event.preventDefault();
                onSend();
              }
            }}
          />
          {answering ? (
            <Button type="button" variant="outline" size="lg" onClick={onStop}>
              <SquareIcon aria-hidden />
              Stop
            </Button>
          ) : (
            <Button type="submit" size="lg" disabled={text.trim() === "" || starting}>
              <SendHorizontalIcon aria-hidden />
              Send
            </Button>
          )}
        </div>
        <p className="text-muted-foreground hidden text-xs sm:block">
          Enter sends, Shift + Enter starts a new line. The assistant acts through its own agent access.
        </p>
      </div>
    </form>
  );
}

function RenameDialog({
  conversation,
  onClose,
  rename,
}: {
  conversation: Summary | undefined;
  onClose: () => void;
  rename: (conversation: Summary, to: string) => Promise<string | undefined>;
}) {
  return (
    <Dialog open={conversation !== undefined} onOpenChange={(open) => !open && onClose()}>
      <DialogContent>
        {conversation !== undefined && (
          <RenameForm key={conversation.id} conversation={conversation} onClose={onClose} rename={rename} />
        )}
      </DialogContent>
    </Dialog>
  );
}

function RenameForm({
  conversation,
  onClose,
  rename,
}: {
  conversation: Summary;
  onClose: () => void;
  rename: (conversation: Summary, to: string) => Promise<string | undefined>;
}) {
  const [title, setTitle] = useState(conversation.title);
  const [working, setWorking] = useState(false);
  const [refused, setRefused] = useState<string>();
  const field = useId();

  return (
    <form
      className="flex flex-col gap-4"
      onSubmit={(event) => {
        event.preventDefault();
        if (title.trim() === "") return;
        setWorking(true);
        setRefused(undefined);
        void rename(conversation, title.trim())
          .then((why) => (why === undefined ? onClose() : setRefused(why)))
          .catch(() => setRefused("The instance did not answer."))
          .finally(() => setWorking(false));
      }}
    >
      <DialogHeader>
        <DialogTitle>Rename the conversation</DialogTitle>
        <DialogDescription>The name is only for you, in the list of conversations.</DialogDescription>
      </DialogHeader>
      <label htmlFor={field} className="sr-only">
        Title
      </label>
      <Input id={field} value={title} autoFocus maxLength={200} onChange={(event) => setTitle(event.target.value)} />
      <Refused>{refused}</Refused>
      <DialogFooter>
        <Button type="button" variant="outline" onClick={onClose}>
          Cancel
        </Button>
        <Button type="submit" disabled={working || title.trim() === ""}>
          Rename
        </Button>
      </DialogFooter>
    </form>
  );
}

function DeleteDialog({
  conversation,
  onClose,
  destroy,
}: {
  conversation: Summary | undefined;
  onClose: () => void;
  destroy: (conversation: Summary) => Promise<string | undefined>;
}) {
  const [working, setWorking] = useState(false);
  const [refused, setRefused] = useState<string>();

  return (
    <Dialog
      open={conversation !== undefined}
      onOpenChange={(open) => {
        if (!open) {
          setRefused(undefined);
          onClose();
        }
      }}
    >
      <DialogContent>
        <DialogHeader>
          <DialogTitle>Delete this conversation for good?</DialogTitle>
          <DialogDescription>
            “{titleOf(conversation)}” and everything said in it is destroyed. It does not go to the Trash,
            and there is no way to bring it back. What the assistant wrote into the workspace stays.
          </DialogDescription>
        </DialogHeader>
        <Refused>{refused}</Refused>
        <DialogFooter>
          <Button type="button" variant="outline" onClick={onClose}>
            Keep it
          </Button>
          <Button
            type="button"
            variant="destructive"
            disabled={working}
            onClick={() => {
              if (conversation === undefined) return;
              setWorking(true);
              setRefused(undefined);
              void destroy(conversation)
                .then((why) => (why === undefined ? onClose() : setRefused(why)))
                .catch(() => setRefused("The instance did not answer."))
                .finally(() => setWorking(false));
            }}
          >
            Delete for good
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
}
