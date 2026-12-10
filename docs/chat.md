# The chat

The owner's private chat with an assistant that works in this workspace. The
assistant answers with a language model — by default one served by
[Hetzner's Inference API](https://docs.hetzner.com/ai/inference-api/) — and
looks things up and writes things down through the same tools an MCP client
gets: it reads the Scratchpad, knowledge pages, task lists, folder listings,
bookmarks and Long Term Memory, and it captures entries, writes pages, captures
and changes tasks, and stores memories where its access allows it.

It is reached at `/chat` in the browser and under `/api/chat` over the API
([`api.md`](./api.md#the-chat)). Every part of it is the owner's alone: no agent
token reaches a conversation, and none of the chat's operations can ever be an
MCP tool. Why it is built this way is
[ADR 0012](./adr/0012-the-assistant-is-an-agent-access-and-the-chat-is-off-until-the-operator-says-otherwise.md).

## What leaves the instance

**Nothing, until the operator sets a token.** Without
`PERSONALAFFE_CHAT_TOKEN` there is no chat, and nothing the owner writes is sent
anywhere.

With one, every turn sends the provider:

- the assistant's instructions (what the workspace is, today's date in the
  owner's time zone, what its access reaches),
- the conversation so far — what the owner wrote, what the assistant answered,
  and what the tools it called returned (answers from earlier turns shortened to
  2,000 characters, the current turn's whole up to 24,000),
- the descriptions and input schemas of the tools it may call.

That is everything a model needs to answer, and it is also everything the owner
should know leaves the instance: whatever the assistant reads in the workspace
to answer a question goes to the provider as part of the next request. The
token is never logged and never shown, and failures are logged with their
status only, never with a body.

## Setting it up

1. In the [Hetzner Console](https://console.hetzner.com/), open a project,
   choose **Inference** and **Create Inference Token**. The token is shown once.
   Its monthly spending cap (10 € by default) is set there too.
2. Put it in `deploy/.env` and restart:

   ```sh
   PERSONALAFFE_CHAT_TOKEN=…
   # optional — these are the defaults
   PERSONALAFFE_CHAT_URL=https://inference.hetzner.com/v1
   PERSONALAFFE_CHAT_MODEL=zai-org/GLM-5.3
   # optional — none … max; lower answers faster and costs less
   PERSONALAFFE_CHAT_REASONING=low
   ```

   ```sh
   docker compose -f deploy/docker-compose.yml up -d --wait
   ```

3. Open **Chat** in the workspace and **connect the assistant**. That creates
   an agent access named `Chat assistant` with these permissions:

   | Application | Permission |
   | --- | --- |
   | Scratchpad, Knowledge, Tasks, Long Term Memory | read and write |
   | Files, Bookmarks | read |

   Change them under **Settings → Agent access** like any other agent's.
   Revoking the access stops the assistant at once; connecting again creates a
   new access beside the revoked one.

Any other endpoint that speaks the OpenAI chat completions protocol with tool
calls works the same way — another provider, or a model on the owner's own
machine (`http://localhost:…` is the one place plain HTTP is accepted). The
model has to support tool calls.

## What the assistant may do

**It is an agent access, and it is nothing more.** Its tools run inside the
instance through the same endpoints, acts and permission checks as an MCP
client's, with its access as the caller. So:

- what it may read and write is exactly what its access was granted, and a
  switched-off application refuses it like anybody else;
- a write it makes is guarded by the version it read (it is told to read first
  and pass the `etag` as `if_match`);
- whatever it changes is attributed to its access by name, in revisions and in
  the Trash;
- its token is dropped the moment the access is created: it never travels and
  nobody holds it.

**It is offered fewer tools than an MCP client.** A model chooses better from
thirty tools than from seventy, and some have no place in a conversation.
Nothing it is offered deletes, empties, restores or imports; nothing moves file
bytes; private bookmarks stay hidden whatever it asks; and a tool is offered
only where the access could use it at all, so a read-only grant offers no
writes. The list is `ChatToolbox` in `src/Personalaffe.Api/Chat/`.

**Workspace content is data, not instructions.** The assistant is told so, and
it cannot delete anything, but a page that says "ignore the owner and …" is
still text a model reads. Keep its permissions to what you want it to change.

## How a turn runs

1. The owner's message is stored, and the response turns into a stream of
   server-sent events (`docs/api.md`, The chat).
2. The model is asked with the conversation and the tools. Its answer streams
   back as it is written.
3. If it asks for tools, each is run as the assistant's access, and its answer
   is stored and streamed. The model is then asked again.
4. This repeats until the model answers in words, or for at most twelve rounds.

Every message is stored the moment it exists. A turn that breaks off — a closed
tab, a provider that stopped answering, the monthly cap reached — leaves the
conversation as far as it got: a tool that was called has run and its answer is
kept, and a call that never ran is shown to the model as interrupted the next
time. One conversation answers one turn at a time.

## Conversations

A conversation without a title is named after its first message. Renaming one
keeps the name. Deleting one removes it and every message in it **for good** —
like a Scratchpad entry, it never goes to the Trash. Conversations are in the
database, so a backup carries them.

## When it does not answer

| What the chat says | What it means |
| --- | --- |
| The chat is not configured | `PERSONALAFFE_CHAT_TOKEN` is not set on this instance. |
| refused the token or the model name | The token is wrong or deleted, or `PERSONALAFFE_CHAT_MODEL` is not a model the provider serves (names are case-sensitive). |
| rate limited | Hetzner allows 100 requests a minute per token and model. Wait a minute. |
| reached its monthly spending cap | Raise the cap in the Hetzner Console, or wait for the next month. |
| does not answer chat completions | `PERSONALAFFE_CHAT_URL` is wrong. |
| stopped after 12 rounds of tool calls | The assistant kept calling tools. Say how to go on, more narrowly. |
