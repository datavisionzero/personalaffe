# The assistant is an agent access, and the chat is off until the operator says otherwise

The owner wanted a private chat inside the workspace: an assistant, answered
by a language model from Hetzner's Inference API, that can read the
Scratchpad, the knowledge base, the task lists and the folder listings, and put
things down where that makes sense. [`docs/chat.md`](../chat.md) is what was
built. This records the four decisions behind it.

## The assistant is an agent access, not a new kind of caller

`CONTEXT.md` already has a word for "an agent acting on the owner's behalf",
and a permission model for one. Connecting the assistant creates an ordinary
agent access, named `Chat assistant`, and the chat runs every tool with that
access as the caller. So the owner sees it in the same list as every other
agent, narrows or widens it with the same six answers, revokes it the same way,
and finds its name on whatever it changed.

What it does not get is a token anybody holds. The secret `AgentAccess.Grant`
makes is dropped the moment the access exists: the tools run inside the
instance, and a credential that never leaves it is one nobody can lose. The
link from the chat to the access is a one-row table, `chat_assistant`, rather
than a column on `agent_access` — the access is not a different kind of access,
it is just the one the chat uses.

## Its tools are the MCP tools, run the same way, and fewer of them

`WorkspaceTools` already binds an MCP tool call to the endpoint behind it and
runs the bound handler in its own scope, with the maintenance pause, the
guarded write and the application switch in front of it. The chat calls the
same method with the assistant's access instead of the request's caller. There
is no second implementation of a single workspace operation, and no HTTP
request to the instance's own address with a token in it.

The assistant is offered a curated subset: nothing that deletes, empties,
restores or imports, nothing that moves file bytes, no private bookmarks, and
only tools its access could use at all. A model picks better from thirty tools
than from seventy, and the destructive ones are the owner's to use where they
can see what they are doing.

## The chat is the owner's, and only the owner's

Every chat endpoint is behind the owner policy. A conversation is where the
owner tells an agent what to do; no permission an agent could be granted would
make reading that sensible. Being behind the policy is also what keeps the
chat's own operations out of `WorkspaceTools`, which refuses to bind a
restricted endpoint, so the assistant cannot reach its own conversations.

Conversations are not lasting content in the PERSONAL-E3 sense: deleting one
removes it and its messages for good, like a Scratchpad entry. They are in the
database, so a backup carries them.

## Nothing leaves until a token is set

The weather was the one outbound request this product made, and it can be
switched off. The chat sends far more — the conversation, and whatever the
assistant read in the workspace to answer it — so it is the other way round:
**off unless `PERSONALAFFE_CHAT_TOKEN` is set**. The provider is an address
rather than a choice from a list (`PERSONALAFFE_CHAT_URL`, Hetzner's by
default), because the OpenAI chat completions protocol is what every candidate
speaks, a model on the owner's own machine included.

A turn streams as server-sent events and stores every message the moment it
exists, so a turn that breaks off leaves the conversation as far as it got, and
a tool call that ran is never forgotten.
