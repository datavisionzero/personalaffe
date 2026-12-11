# The HTTP surface

One instance, one address, one API. The web application and `pea` are both
clients of it and there is no second way in
([`docs/codebase.md`](./codebase.md)).

**There is a door now.** Five operations are outside it — the version, the two
health checks and the two setup operations — and everything else needs a
credential. What the door takes and what it answers is *The door* below; the
conventions, the error document and the codes were settled in PERSONAL-3, before
there was a second endpoint to settle them differently. Sections that describe
something not yet implemented say so in their first line.

## The contract is the artifact

[`docs/api/openapi.json`](./api/openapi.json) is checked in. It is captured from
a running instance rather than written by hand, and a test compares the two.
Both clients are generated from it and **neither generated output is
committed**: the document is the artifact, its output is not.

```sh
# rewrite the checked-in document from a running instance, and pass
PERSONALAFFE_CAPTURE_CONTRACT=1 dotnet test tests/Personalaffe.IntegrationTests --filter ContractTests

# fail if the instance serves anything else
dotnet test tests/Personalaffe.IntegrationTests --filter ContractTests
```

**A change to an endpoint is a change to the document, in the same commit.**
Changing a response shape without recapturing turns `ContractTests` red on the
desk and, if it is pushed, the trunk.

The instance serves the same document at `/api/openapi/v1.json`, without a
credential, so that a client can compile against an installation it has not
been let into yet.

### Generating the clients

Both read the checked-in document. Both generators are pinned, and running
either twice produces the same bytes.

| Client | Generator | Command | Output |
| --- | --- | --- | --- |
| Web | `openapi-typescript` 7.13.0 | `cd src/web && npm run generate` | `src/web/src/api/schema.d.ts` |
| CLI | `oapi-codegen` 2.8.0 | `cd src/cli && go generate ./...` | `src/cli/internal/api/client.gen.go` |

*The two workspaces arrive with PERSONAL-4 and PERSONAL-5; the commands above
are what they wire in. Until then the document is checked against both
generators by hand, and both were run against it when it was first captured.*

## Conventions

- **Workspace REST endpoints use `/api`.** The optional remote MCP service uses
  `/mcp` and publishes its own OAuth protected-resource metadata. See
  [Connecting a remote MCP client](operations.md#connecting-a-remote-mcp-client).
- **JSON in, JSON out**, `application/json`, UTF-8.
- **Fields are `snake_case`.** `updated_at`, not `updatedAt`.
- **A closed set travels as its word**, never as a number: `read_write`, not
  `2`. A value outside the set is refused at the door as `validation` rather
  than stored as a row nobody can read.
- **An object takes the fields it defines and no others.** A field it does not
  define is `unknown-field` rather than a value quietly dropped: an agent
  writing `passwrd` has no screen to notice the omission on. The one shape that
  is deliberately open is the problem document, which carries what its code
  needs.
- **Timestamps are RFC 3339 in UTC with microseconds** —
  `2026-09-13T14:03:07.123456Z` — one spelling everywhere, so that the value a
  client reads is the value it can send back.
- **A write says which version it replaces.** It sends back the `ETag` the read
  it is based on answered, in `If-Match`, and a write holding an older one is
  refused as `stale`. See [The guarded write](#the-guarded-write).
- **Every response carries `Personalaffe-Version`**, the refused and the failed
  ones included: a 401 is an answer, and a client reporting version skew has to
  be able to read it off whatever it got. The API itself carries no version in
  its address; migrations only run forward and an instance serves one shape.

## Errors

Every refusal is one document, `application/problem+json` (RFC 9457):

```json
{
  "type": "/problems/validation",
  "title": "A field is missing, malformed or over its limit",
  "status": 400,
  "detail": "title: A title is at most 200 characters.",
  "instance": "/api/knowledge/pages",
  "errors": { "title": ["A title is at most 200 characters."] }
}
```

**`type` is relative and stable, and its last segment is the code a client
switches on.** `/problems/not-found` is `not-found`. Switching on the status
instead would collapse distinctions the product makes — `deleted` and
`not-found` are both 404 once recoverable deletion lands.

A document may carry more than the five members of RFC 9457. What it carries
depends on the code: `validation` carries `errors`, a field to its messages,
`unknown-field` carries `field`, and the two storage refusals carry the limit
they are about. A client that does not know an extension member ignores it.

**A bug is not a refusal.** Anything that is not a deliberate refusal answers
`/problems/internal` with a title, a status and nothing else — no message, no
exception type, no frame of a stack. What the operator needs is in the
instance's log.

**And "every" means every build.** A body the framework itself cannot bind is a
refusal like any other, and which document it gets is pinned rather than left to
`ASPNETCORE_ENVIRONMENT` — see
[What the environment does not decide](./operations.md#what-the-environment-does-not-decide)
for what that is about and where it is checked.

### The codes

| Code | Status | What it means |
| --- | --- | --- |
| `validation` | 400 | A field is missing, malformed or over its limit. Carries `errors`. |
| `unknown-field` | 400 | The request names a field the object does not define. |
| `unauthenticated` | 401 | No credential, an unknown one, or a revoked one. |
| `second-factor` | 401 | The password was right and the authenticator's code is wanted as well. |
| `locked` | 423 | The browser session is signed in, but its inactivity lock is closed. |
| `throttled` | 429 | Too many recent attempts used this proof. Carries `retry_at` and `retry_after_seconds`, and the response carries `Retry-After`. |
| `forbidden` | 403 | The caller may not do this. |
| `not-found` | 404 | Nothing at that address. |
| `deleted` | 404 | What was at that address is in the Trash. Carries `deleted_at` and `expires_at`. |
| `disabled` | 409 | The application this belongs to is switched off. Carries `application`. |
| `stale` | 412 | The object has changed since it was read. |
| `conflict` | 409 | Something else already occupies that name or place. |
| `too-large` | 413 | What was sent is over a limit this instance sets on one thing. Carries `limit_bytes`. |
| `out-of-space` | 507 | This instance has no room left. Carries `limit_bytes` and `used_bytes`. |
| `paused` | 503 | The instance is being held still while a backup takes its database and its files as of one moment. Carries `Retry-After`. |
| `internal` | 500 | Something went wrong on the server. |

The set is [`RefusalCode`](../src/Personalaffe.Domain/RefusalCode.cs) and it
grows with the epics that need it. **Each addition is a row in this table in the
same commit.**

**Switching on the status would collapse the distinction `deleted` exists to
make.** Both it and `not-found` are 404; one of them means the owner can have
the thing back.

`too-large` and `out-of-space` are two codes and not one for the same reason:
both are an upload the instance would not take, and the caller's move is to send
something smaller in one case and to delete something in the other.

**`paused` is the one refusal that is not about the request.** Everything else
in the table says something is wrong with what was sent or with who sent it; this
says the moment is wrong. The instance is being backed up, and its database and
its files are being taken as of one moment
([`docs/operations.md`](./operations.md)), so for as long as that takes it
answers reads and refuses writes. **The same request a few seconds later is
accepted, unchanged.** `Retry-After` says how long before it is worth asking
again — a few seconds, and not the length of the pause's own deadline — and
retrying is the whole of what a client has to do. Nothing was changed, so there
is nothing to undo and no state to reconcile.

### Exit codes

`pea` derives its exit code from the status and the code, so that a script
branches without parsing anything. The table lives in
[`docs/cli.md`](./cli.md) with the CLI that implements it (PERSONAL-5).

## The guarded write

Two people change one thing. The owner has a page open in a browser; an agent
edits the same page over the API. One of those writes was made without knowing
about the other, and the product's answer is that it is **refused**, not that it
silently wins.

**A read of one object answers `ETag`.** The value is that object's `updated_at`
in the one timestamp spelling above, as a strong entity tag:

```http
GET /api/trash
...
ETag: "2026-09-14T08:30:00.123456Z"
```

**A write sends it back in `If-Match`**, exactly as it was answered, quotation
marks included:

```http
POST /api/trash/knowledge/0199.../restore
If-Match: "2026-09-14T08:30:00.123456Z"
```

If the object has changed since, the write is refused `412 stale` and changes
nothing. The document carries the object's current `updated_at`, so a client can
tell "somebody got there first" from "I sent something malformed" without asking
again:

```json
{ "type": "/problems/stale",
  "title": "The object has changed since it was read",
  "status": 412,
  "detail": "The page has changed since it was read. Read it again: …",
  "updated_at": "2026-09-14T08:31:12.004000Z" }
```

**A guarded write with no `If-Match` is refused the same way**, and so is `*`, a
weak tag, more than one tag, and anything that is not a timestamp this instance
wrote. One code for all of them, because the caller's move is the same in every
case: read the object again and decide. An endpoint where forgetting the guard
were cheaper than using it is an endpoint where it will be forgotten.

The value is `updated_at` and not a version counter because every object carries
it already and every client already reads it; a counter beside it would be a
second thing that has to agree with the first. The transport is a header and not
a field in the body because an upload's body is the file ([Files](#files)), and
a guard that only half the writes in the product can use is not a guard.

Both clients do this for the caller. `pea` keeps the tag from the read it made
and sends it on the write that follows ([`docs/cli.md`](./cli.md)); the web
application's client does the same.

## Deleting sets content aside

Deleting a knowledge page, a task, a task list, a file or a folder does not
destroy it. The row stays, leaves every ordinary read, and can be restored until
its retention runs out — [the Trash](#the-trash) of `CONTEXT.md`. Its address
answers `404 deleted` rather than `404 not-found` while it is there:

```json
{ "type": "/problems/deleted",
  "title": "What was at that address is in the Trash",
  "status": 404,
  "detail": "The page was deleted by the agent access `the laptop agent` and is in the Trash. …",
  "deleted_at": "2026-09-12T19:02:11.881000Z",
  "expires_at": "2026-10-12T19:02:11.881000Z" }
```

**A Scratchpad entry is the exception and is destroyed immediately.** It is
temporary by definition (`CONTEXT.md`), an owner who deletes one means it, and a
Trash full of the text somebody pasted between two devices is not a service to
anybody. [The Scratchpad](#the-scratchpad) is where that application says so in
full.

Deletion is a write in both senses the product has: it needs read/write access
to the application, and it carries `If-Match` like any other write, so nothing
can delete a version it never read.

**Who deleted something travels with it as a copy** — the kind, the id, and the
name the access had at the time — and nothing links back to the agent access
row. The question the owner is asking of that list is which of their agents did
this, and a name that disappears when the access is revoked is no answer.

## The Scratchpad

Temporary plain text, put down in seconds on one device and read on another
(`CONTEXT.md`, Scratchpad entry). It is the first of the four applications, and
the only one whose deletion is final.

```json
{ "items": [
    { "id": "0199f0c4-…",
      "text": "the wifi password is hunter2",
      "pinned": false,
      "created_at": "2026-09-14T08:30:00.123456Z",
      "updated_at": "2026-09-14T08:30:00.123456Z" } ],
  "has_more": false }
```

**Plain text, and nothing around it.** No title, no tags, no Markdown, no
folder, and no conversion into a knowledge page or a task. An entry is at most
**64 KiB of UTF-8**; text that is empty or only whitespace is `validation`, and
so is text over the limit, with the number in the message.

**One trailing newline is dropped and never two.** A trailing newline is how a
shell ends a line and not something the person typed; a second one is their
blank line and stays. Everything else survives byte for byte — characters
outside ASCII, emoji, tabs, and the newlines in the middle.

**Nothing expires.** An entry stays until somebody deletes it or the owner
confirms a Cleanup; the instance never destroys one on its own, and there is no
period for an operator to set. What is deleted is gone: nothing is set aside,
and `deleted` is a code this application never answers.

**Cleanup is the owner's, and it says the number first.**
`GET /api/scratchpad/cleanup` answers how many entries a Cleanup would destroy
now — every entry that is **not pinned** and was **last changed 30 days ago or
earlier** — and the moment that count was made at:

```json
{ "changed_before": "2026-08-15T08:30:00.123456Z", "count": 3 }
```

`POST /api/scratchpad/cleanup` with that `changed_before` sent back destroys
exactly those, and answers `{ "removed": 3 }`. Sending the moment back means an
entry that became old enough while the confirmation was on screen is not taken,
and an entry edited or pinned in the meantime is not either; `removed` is never
more than `count`. A `changed_before` less than 30 days ago is `validation`.
Both are `forbidden` to agent access, whatever it may do to single entries:
deleting everything old at once is the owner's, as emptying the Trash is.

**The age counts from `updated_at`, not from `created_at`.** An entry pasted two
months ago and edited this morning is not old, and an entry unpinned after a
year counts as changed from the moment it was unpinned.

**Pinning is how an entry is kept through every Cleanup**, and it is a field on the entry rather than
an address of its own: `PUT` carries the text and the pin together, because a
pin is a change to the entry and a second address carrying one boolean would be
a second place the guard has to be got right.

**Deleting destroys the row.** A second delete is `404 not-found`, the entry is
never in the Trash, and there is no way back. Write access is enough and an
agent has it: `read_write` has always included deletion, which for the
Scratchpad is permanent and for lasting content is into the Trash
([What an agent may do](#what-an-agent-may-do)).

## Files

The owner's own storage: files with names, in folders, on this instance's
volume (`CONTEXT.md`, File and Folder). It is the second application, and the
first one that puts anything in the Trash.

```json
{ "chain": [ { "id": "0199f0c4-…", "name": "Reisen", "parent": null,
               "created_at": "2026-09-14T08:30:00.123456Z",
               "updated_at": "2026-09-14T08:30:00.123456Z" } ],
  "folders": [],
  "files": [
    { "id": "0199f0c5-…",
      "name": "Reisekosten 2026.pdf",
      "folder": "0199f0c4-…",
      "size": 284119,
      "media_type": "application/pdf",
      "created_at": "2026-09-14T08:31:00.000000Z",
      "updated_at": "2026-09-14T08:31:00.000000Z" } ],
  "used_bytes": 284119,
  "max_file_bytes": 67108864,
  "max_total_bytes": 5368709120 }
```

**A file's id is its address, and its name is a label.** `GET
/api/files/{id}/content` answers the bytes and goes on answering them after the
file has been renamed and moved into another folder — which is what makes it
the reference Knowledge links to with `file:<id>`, and why there is no second
attachment store. The bytes live at a path derived from that id and never from the name,
so escaping the storage area is not something a request can ask for.

**The body of an upload is the file.** `POST /api/files/content?name=…&folder=…`
takes the bytes as the body and `Content-Type` as the media type to store them
under; there is no multipart envelope, because an agent that has bytes should be
able to send bytes. Anything that is not a media type is stored as
`application/octet-stream`; the instance never guesses one from the name.

**A download is always an attachment.** `Content-Disposition: attachment` and
`X-Content-Type-Options: nosniff`, whatever the stored media type says. A stored
HTML page served as a document of this instance's own origin would be script
running with the owner's session, and the MVP has no previews to lose by it
(VISION §11).

**A name is one name and not a path.** At most **255 bytes of UTF-8**, never
empty, never `.` or `..`, no `/`, no `\`, no control characters — and **names in
one folder are one each whatever their capitals**. A name already taken is
`conflict` and never a silent rename: two things with one name in one folder is
a tree nobody can navigate, and a product that quietly appends "(2)" has made a
decision the owner would have made differently. Files and folders share the one
namespace.

**The tree is 32 folders deep and a folder cannot be put inside itself.** Both
are `conflict`: the request is well formed and it is the tree's current shape
that refuses it. Moving a folder moves everything in it without changing a row
of it — the children point at their parent, and nothing stores a path.

**Two limits, and two refusals.** One file is at most
`PERSONALAFFE_MAX_FILE_MIB` (64 MiB by default) and the application at most
`PERSONALAFFE_MAX_STORAGE_MIB` (5 GiB) ([`docs/operations.md`](./operations.md)).
Over the first is `too-large`; with no room for the second is `out-of-space`.
Both are counted against the bytes that actually arrive and never against a
declared `Content-Length`, and the stream is cut off at whichever limit is
nearer. What is in the Trash counts towards the total: those bytes are still on
the volume and still the owner's to restore.

**Deleting sets a file aside**, unlike the Scratchpad's. Deleting a folder takes
everything in it under one moment, so the whole thing comes back together; a
child the owner deleted separately keeps its own expiry and does not
([Putting something back into a tree](#putting-something-back-into-a-tree)).

## Knowledge

The owner's lasting notes: Markdown pages in a tree, each with a history behind
it (`CONTEXT.md`, Knowledge page). It is the third application, and the first
one that keeps any history at all.

```json
{ "id": "0199f0c6-…",
  "title": "Die Architektur",
  "parent": "0199f0c5-…",
  "markdown": "# Die Architektur\n\nDas Wichtigste zuerst.\n",
  "created_at": "2026-09-14T08:30:00.123456Z",
  "updated_at": "2026-09-14T09:02:11.000000Z" }
```

**A page's id is its identity, and its title is a label.** `GET
/api/knowledge/pages/{id}` goes on answering through every rename, every move,
every rewrite and every recovery — which is the whole of what "stable links"
means, and the same decision Files made about a file's bytes
([ADR 0006](adr/0006-a-file-is-its-id-and-its-bytes-go-down-before-its-row.md)).

**`GET /api/knowledge/pages` is the tree and carries no bodies.** Every page's
title and place, flat, each saying which page it is under; a client draws the
hierarchy in one pass. A knowledge base is navigated far more often than any one
page is read, and a listing that carried every page's Markdown would get slower
the more the owner writes.

**A title is at most 200 characters, one line, and carries no `/` or `\`.**
Nothing server-side parses one, but two things outside do: `pea knowledge`
addresses a page by a path of titles, and the export writes one file per page.
**Titles among siblings are one each whatever their capitals**, and a taken one
is `conflict` and never a silent rename.

**The tree is 8 pages deep** — deliberately shallower than Files' 32. A file
tree mirrors however somebody already filed things; a knowledge base is
something they are building in order to find things in, and eight levels of it
is a base where nothing is findable. Past it, and a page put under itself, are
both `conflict`.

**One `PUT` carries the title, the place and the Markdown**, because all three
are the same row. A write that changes something keeps what it replaced; a write
that asks for what is already stored is still guarded, still checked, and leaves
no revision — a history of moments when nothing happened is a history nobody can
read.

**Recovering writes forward.** Putting an old version back leaves a revision of
what was current until then, so history only grows: "undo" is the one operation
that must never destroy work. It is a guarded write on **the page** and not on
the revision — a revision never changes and has no version worth holding — and
it puts back the title as well as the body, leaving the page where it is.

**A page keeps 50 versions.** A count and not an age: a page edited twice a year
deserves its history as much as one edited twice a day.

**Deleting a page takes everything under it and all of its history**, under one
moment, so the whole thing is one Trash entry and comes back together. A
revision that outlived its page would be content the owner believes they
deleted.

**`GET /api/knowledge/export` is a zip of Markdown files.** One `.md` per page
at the path its titles make, each opening with YAML front matter carrying the
id, the parent's id, the real title and the timestamps, plus a `knowledge.json`
saying the same thing in one place. The test of "an open package" is what
somebody can do with it having never heard of this product: unzip it and read
it.

## Tasks

Personal commitments in named lists, in an order the owner sets
(`CONTEXT.md`, Task list and Task). It is the fourth application, and the last
one VISION.md names.

```json
{ "id": "0199f0c7-…",
  "list": "0199f0c6-…",
  "title": "Milch holen",
  "description": "am Markt, nicht im Supermarkt",
  "due_on": "2026-09-14",
  "completed": false,
  "completed_at": null,
  "after": "0199f0c7-…",
  "created_at": "2026-09-14T08:30:00.123456Z",
  "updated_at": "2026-09-14T08:30:00.123456Z" }
```

**`due_on` is a date and never a moment.** `2026-09-14`, and no hour for a
timezone to move: a task due on the fourteenth is due on the fourteenth wherever
the owner is standing. It is the one value in this product that is deliberately
not an instant, and it is why "due dates appear consistently … without
unintended timezone shifts" is a sentence this application can keep.

**`completed_at` is when, and `completed` is whether.** Ticking a box that is
already ticked does not move the moment — otherwise "what did I finish this
week" would answer with whatever somebody last touched.

**One `PUT` carries everything a task is**: the title, the description, the due
date, the list, whether it is done, and where it sits. A task has more fields
than anything else in this workspace and is exactly where a second address per
field would start to look reasonable — `POST …/complete`, `PUT …/due`,
`POST …/move` — and each would be another place the guard has to be got right,
for a change the owner made once.

**Where it sits is `after`: the task it goes behind, or `null` for the top of
its list.** A neighbour and not a number, because a number is the module's
arithmetic and a neighbour is what a caller can act on. A caller that is not
moving anything sends the neighbour it already has, which both clients do
because they read first. `after` naming a task in another list is `validation`.

**Moving one task changes one row.** A position is a number with room on either
side of it and a move is the midpoint of the two it lands between, so nobody
else's version goes stale — which an order of 1 to n, renumbered on every move,
could not say. About fifty moves into the same gap exhaust the midpoints, and
the list is renumbered then: the one case where a move is a change to more than
one row.

**A new task goes at the end**, because capture is what happens when something
occurs to somebody and the order is what they decide afterwards.

**Open and completed come back in one order.** Separating them is what a client
draws (VISION §6.4); doing it here would mean a caller could not put a task back
where it was after reopening it.

**A list is not in another list.** VISION §6.4 asks for named lists and rules
out project planning; a hierarchy would be the first step towards what it rules
out. So Tasks is the one application with no tree, and the only one whose
restore has no ancestors to think about. **List names are one each whatever
their capitals.** A title is at most 200 characters and one line; a description
is Markdown, optional, at most 64 KiB of UTF-8.

**Deleting a list takes every task in it**, under one moment, so the whole thing
is one Trash entry and comes back together. A task restored on its own comes
back **at the end of its list** — where it used to sit is a number the list may
have reused, and the end is the one place that is always free.

## The applications

The workspace has five applications and each can be switched off
(`CONTEXT.md`, Application). `GET /api/applications` is what a client draws its
navigation from: all four, whether each is on, and what the caller may do in it.

```json
{ "items": [
    { "application": "scratchpad",
      "enabled": true,
      "permission": "read_write",
      "updated_at": "2026-09-14T15:30:08.000000Z" } ] }
```

All four, whoever asks. The set is closed and this document names it, so
leaving out the ones an agent cannot reach would hide nothing — and `permission`
beside each is what tells an agent why an operation was refused without a second
request.

`PUT /api/applications/{application}` switches one, with `{ "enabled": false }`
and the `updated_at` it was read at in `If-Match`. **The owner alone**: an agent
that could switch an application off could hide the owner's content from the
owner's own screens. It answers the application in its new state, version
included, so switching twice in a row needs no read in between. Switching one to
the state it is already in is not a write and does not move `updated_at` — the
guard is still checked.

**Switched off hides an application; it removes nothing.** Every operation
inside one is refused `409 disabled`, it is left out of aggregate views like the
Trash, and it is absent from the web application's navigation. What was written
stays written and the Trash keeps what was deleted — *and the retention sweep
goes on running*. A deadline that stopped while an application was off would be
a way to keep expired content for ever, and content that vanished on switching
one back on would be the same surprise from the other side.

**Access is decided before the switch.** A caller who may not reach an
application is refused `403 forbidden` whether it is switched on or off, so the
refusal says nothing about how the owner has configured their workspace.

## The search

One question over the five applications, at `GET /api/search?q=…`. Knowledge
pages, tasks, Scratchpad text, file names and saved bookmark text — and never what is
inside a file, which is the line between one search over a workspace and a
document search over a disk.

```json
{ "query": "arch dec",
  "items": [
    { "application": "knowledge",
      "id": "0199f0c4-…",
      "title": "Architecture decisions",
      "snippet": "Where the storage decision lives and",
      "within": null,
      "updated_at": "2026-09-14T08:30:00.123456Z",
      "rank": 0.6079271 } ],
  "has_more": false }
```

**Every word is a beginning, and all of them have to be found.** `arch dec`
finds "Architecture decisions"; it does not find a page that says only
"architecture". Somebody searching their own workspace is remembering rather
than querying, and a field that answers while they are still typing has to
narrow as they type. Single letters are dropped, at most eight words are used,
and at most 200 characters are accepted.

**There is no query language.** No `AND`, no quoted phrase, no `-word`. A stray
`"` or `&` does nothing at all: the text is broken into letters and digits
before it reaches a statement, which is also why nothing a caller types can be
an operator.

**`application` narrows it and nothing refuses.** This is an aggregate view like
the Trash: an application this caller cannot read, or one the owner has switched
off, contributes nothing and produces no refusal. What is in the Trash is not
found either — a search is an ordinary read.

**`snippet` is text and never markup.** Nothing marks the matched words up, so
nothing between here and a browser has to decide whether a snippet is safe to
render; a client that wants them marked has the words it asked with. It is
`null` where there was no body to quote — a file name, or a match in a title on
a page with nothing in it.

**`within` is what the thing sits in**: a page's parent, a task's list, a file's
folder. It is what lets a client open the screen the thing is on rather than
the thing alone. `null` for a Scratchpad entry, which sits in nothing.

**`rank` orders the whole list, and what a thing is called outranks what it
mentions.** The index carries the weights and Postgres reads them; nothing in
this product reorders anything afterwards, and no application is preferred for
being one.

**`limit` is 1 to 100, 20 by default**, with `has_more` beside it. There is no
cursor, for the reason the Trash gives: it is one person's workspace and a
search that needs a second page needs a better word.

## The dashboard

What is useful or pending right now, at `GET /api/dashboard` — one request,
because it is one screen (VISION §6.1).

```json
{ "tiles": [
    { "tile": "tasks", "shown": true, "offered": true,
      "updated_at": "2026-01-01T00:00:00.000000Z" } ],
  "tasks": [
    { "id": "0199f0c7-…", "title": "Milch holen", "list_id": "0199f0c6-…",
      "list": "Einkauf", "due_on": "2026-09-14",
      "updated_at": "2026-09-14T08:30:00.123456Z" } ],
  "knowledge": [],
  "scratchpad": null,
  "files": null }
```

**Five tiles in a fixed order**: `tasks`, `knowledge`, `scratchpad`, `files`,
`weather`. VISION §6.1 asks for a predefined dashboard whose tiles can be shown
or hidden individually and says free arrangement comes later, so this is a
closed set and not a layout somebody builds.

**`shown` is the owner's preference and `offered` is whether it can be drawn at
all** — its application switched on, and readable by this caller. They are two
answers because hiding has to outlive a switched-off application: switching
Tasks back on brings the tile back as it was rather than as the default.

**A section is absent where its tile is not drawn, and empty where it is drawn
and holds nothing.** `null` against `[]` — different answers, and a screen draws
them differently: nothing at all, against "you have no open tasks".

**Each drawn tile carries at most five rows**, which is what "an entry point,
not a reporting system" means in a number. Open tasks come soonest due first and
the undated after them; pages, entries and files come most recently changed
first. What is in the Trash is not on the home page, and neither is anything in
an application this caller cannot read — a tile nobody may see is never asked
for rather than asked for and thrown away.

`PUT /api/dashboard/tiles/{tile}` takes `{ "shown": false }` and the tile's
`updated_at` in `If-Match`. **The owner alone**: an agent has no home page.
A tile that is not offered can still be shown and hidden.

## The weather

One of the two things in this product that come from outside it — the other is
the [chat](#the-chat)'s language model — at
`GET /api/weather`. It has its own address and is deliberately **not** part of
the dashboard: a home page that could not finish drawing until a provider on the
other side of the internet had answered or timed out is exactly what the weather
must never cost.

```json
{ "place": "Wuppertal",
  "latitude": 51.2563,
  "longitude": 7.1482,
  "units": "metric",
  "temperature_unit": "°C",
  "wind_unit": "km/h",
  "available": true,
  "reading": {
    "temperature": 16.1, "feels_like": 16.5, "high": 20.3, "low": 14.2,
    "wind": 2.2, "code": 3, "description": "Overcast", "day": true,
    "read_at": "2026-09-16T07:15:00.000000Z" },
  "attribution": "Weather data by Open-Meteo.com",
  "updated_at": "2026-09-15T18:02:11.000000Z" }
```

**Nothing here refuses because of the weather.** No place set, this instance not
asking anybody, or a provider that did not answer: all three are `reading: null`
beside fields that say which, and none of them is an error. A 503 would be this
instance claiming somebody else's outage as its own.

**`read_at` is when this instance asked**, not when the observation was made,
so a client can say how old the number it is showing is. Readings are held for
as long as the operator's freshness allows
([`docs/operations.md`](./operations.md)), so a home page refreshing every
fifteen seconds troubles a free provider four times an hour.

**`attribution` is what a free provider is paid in.** Show it beside the number.

**`available` is the operator's switch.** `PERSONALAFFE_WEATHER=off` stops calls
to the weather provider.

`PUT /api/weather/place` takes `{ "name": "…", "latitude": …, "longitude": …,
"units": "metric" }` with `If-Match`, and all of them empty clears it. **The
owner alone**, because it decides what this instance tells an outside service
about the person who owns it — and so is `GET /api/weather/places?q=Wuppertal`,
which is the geocoder that turns a name into the two numbers, asked once in
Settings and never again by a tile.

## The chat

The owner's private chat with an assistant that works in the workspace
([`chat.md`](./chat.md)). **Every operation here is the owner's alone**: an
agent token is refused with `forbidden`, whatever its permissions say, and none
of these operations is an MCP tool. Without `PERSONALAFFE_CHAT_TOKEN` on the
instance, `GET /api/chat` answers `"available": false`, and connecting the
assistant or saying anything is refused as `disabled`.

| Operation | What it does |
| --- | --- |
| `GET /api/chat` | `{ "available", "model", "assistant" }` — whether there is a chat, the model it talks to, and the assistant's agent access (an `AgentResponse`, revoked ones included) or `null`. |
| `POST /api/chat/assistant` | Creates the assistant's agent access, named `Chat assistant` (or `Chat assistant 2` …), with read and write on the Scratchpad, Knowledge, Tasks and Long Term Memory and read on Files and Bookmarks. `201` with the access; no token is issued to anybody. `conflict` while a connected access has not been revoked. |
| `GET /api/chat/conversations` | The conversations, the most recently active first. |
| `POST /api/chat/conversations` | `{ "title": … }` or nothing. `201`. Without a title it is named after its first message. |
| `GET /api/chat/conversations/{id}` | The conversation and every message in it, tool calls and their answers included. |
| `PATCH /api/chat/conversations/{id}` | `{ "title": … }`. |
| `DELETE /api/chat/conversations/{id}` | `204`. Gone for good with its messages; nothing goes to the Trash. |
| `POST /api/chat/conversations/{id}/turns` | Say something: `{ "content": "…", "time_zone": "Europe/Berlin" }`. The answer is a stream, below. |

A message carries `role` (`user`, `assistant` or `tool`), `content`, the
`tool_calls` an assistant message asked for (`id`, `name`, and `arguments` as
the JSON text the model wrote), and on a tool message the `tool_call_id` it
answers, the `tool_name` and whether it `failed`.

**A turn answers as `text/event-stream`.** Everything that can be refused —
`validation` for an empty message or one over 32,000 characters, `not_found`,
`conflict` while the assistant is still answering in that conversation or when
it is not connected or its access was revoked — is refused before the stream
starts, as an ordinary problem document. After that, every event is
`event: <type>` and one `ChatEvent` as `data`:

| `type` | Carries | Means |
| --- | --- | --- |
| `message` | `message` | A message was stored: first the owner's own, then each assistant message and each tool answer. |
| `delta` | `text` | More of the assistant's answer as it is written. The `message` that follows supersedes the pieces. |
| `reasoning` | `text` | What the model reasons before answering, where it says. Never stored. |
| `error` | `error` | The turn could not go on. What was stored stays. |
| `done` | — | The assistant has finished. |

```
event: message
data: {"type":"message","message":{"id":"…","role":"user","content":"Was steht diese Woche an?",…}}

event: message
data: {"type":"message","message":{"role":"assistant","content":null,"tool_calls":[{"id":"call_1","name":"read_lists","arguments":"{}"}],…}}

event: message
data: {"type":"message","message":{"role":"tool","tool_call_id":"call_1","tool_name":"read_lists","failed":false,"content":"{\"data\":…}",…}}

event: delta
data: {"type":"delta","text":"Diese Woche"}

event: message
data: {"type":"message","message":{"role":"assistant","content":"Diese Woche sind drei Aufgaben fällig: …",…}}

event: done
data: {"type":"done"}
```

The browser sends the request with its CSRF header like every other write, and
reads the stream with `fetch`; closing it stops the turn, and what was stored
until then is kept.

## The appearance

What this instance is called and what its mark looks like, at
`GET /api/appearance`. It is the one setting in this product whose whole purpose
is recognition: somebody with three instances open, or with one open beside
somebody else's, knows at a glance which one they are typing into.

```json
{ "title": "Haus",
  "colour": "violet",
  "shape": "square",
  "updated_at": "2026-09-19T13:44:33.325357Z" }
```

**`title` is plain text and nothing else.** At most 40 characters, trimmed, one
line. Nothing renders it as Markdown or as HTML and nothing assembles it into a
`data:` URI, so a title containing `<script>` is a title containing `<script>`
— in the sidebar, in the browser tab and in `pea status`. `null` is an instance
nobody has named. The sign-in screen shows `unnamed instance` in that case.
The signed-in workspace uses the product name as its fallback.

**`colour` is one of seven words** — `violet`, `blue`, `teal`, `green`, `amber`,
`red`, `pink` — and `shape` is one of two: `square`, a square with rounded
corners, or `circle`. They are words and never CSS. What a colour looks like is
the web application's token layer's business
([`src/web/src/index.css`](../src/web/src/index.css)), which is the only place
that has to make each of them hold up against a light theme and a dark one. A
free hex could not promise that, because `--brand` is the link colour and the
soft background behind text as well as the mark.

**The letters in the mark are derived and not set.** With a title, the mark
carries up to two letters taken from it; with none it is the plain filled shape
the product has always drawn. There is nothing stored that a rename could
contradict.

**This read is outside the door**, and it is the sixth operation that is — the
one added after PERSONAL-E2 closed that list. It has to be: the
sign-in screen and the browser tab are exactly where "which instance is this" is
worth answering, and both are drawn before anybody has signed in. The price is
that whoever can reach the port can read the title and the colour, which the
settings screen says in plain words on the screen where they are chosen. **What
stays behind the door is who the owner is**: the appearance says nothing about
them that they did not write into it.

`PUT /api/appearance` takes all three and the `updated_at` in `If-Match`, and is
**the owner's alone** — an agent reads it and may not write it, exactly like the
home page. A title that is only whitespace is stored as none rather than
refused, because an owner clearing the field means "go back to the product
name". A colour or a shape that is not in the set is the ordinary validation
refusal.

## The Trash

One list over the five applications, at `GET /api/trash`. There is no table
under it: `deleted_at` stays in each module's own table and the Trash asks each
of them, because a central index would be a second place that has to agree with
the first, and the generic content entity personalaffe deliberately does not
have ([`docs/codebase.md`](./codebase.md)).

```json
{ "items": [
    { "application": "knowledge",
      "id": "0199f0c4-…",
      "name": "architecture",
      "where": "/notes",
      "deleted_at": "2026-09-12T19:02:11.881000Z",
      "deleted_by": { "kind": "agent", "name": "the laptop agent" },
      "expires_at": "2026-10-12T19:02:11.881000Z",
      "updated_at": "2026-09-12T19:02:11.881000Z" } ],
  "has_more": false }
```

`updated_at` on an entry is what a restore or a permanent removal sends back in
`If-Match`: a list cannot answer an `ETag` per item, so the version travels in
the item.

**There is no cursor.** A limit and `has_more` are what keep a runaway from
becoming an unbounded response; a personal Trash holds one person's deletions
over one retention period, and four cursors and a tie-break rule would be a lot
of machinery for a list that fits on a screen.

**Who may do what, and why:**

| Act | Who |
| --- | --- |
| Read the list | Anyone, filtered to the applications they may read |
| Restore an entry | Read/write access to the application it is in |
| Remove one entry for good | **The owner alone** |
| Empty the Trash | **The owner alone** |

An agent that could permanently remove one entry could bypass the Trash in two
steps instead of one, and what the Trash is for is that an agent acting on the
owner's behalf cannot destroy the owner's content. `pea` therefore has no verb
that destroys anything, the same way it has none that issues a credential
([`docs/cli.md`](./cli.md)).

**Entries leave by themselves.** `expires_at` is when the instance's own sweep
removes one for good — thirty days after the deletion by default, and
`PERSONALAFFE_TRASH_RETENTION` for an operator who wants another number
([`docs/operations.md`](./operations.md)). Retention does not stop for anything:
not for an application being switched off, and not for the instance being down.

**Four of the five applications fill it**: a deleted file, folder, page, list
task or bookmark is here — with its bytes, or with its history, or with the tasks that
were in it — until it is restored or its retention runs out. The Scratchpad
deliberately contributes nothing, because what it deletes is destroyed. A module
joins the Trash by contributing to it and by nothing else, and the Scratchpad is
the one that never will.

## Putting something back into a tree

Files and Knowledge have hierarchies, and restoring into one has two rules,
decided once for both.

Tasks is the exception, and it is one because it has no tree: a list is not in
another list, so there is no ancestor for anything to come back with. What is
below applies to Files and Knowledge.

**A folder or a page that is in the Trash comes back with what needs it.**
Restoring a page whose folder is also deleted restores the folder too —
refusing until the folder has been restored first would make the owner walk the
tree by hand, and doing neither would leave the page somewhere they cannot
reach. The folder comes back as itself and not with everything it used to
contain: restoring one page is restoring one page.

**A name already taken is `conflict`, not a silent rename.** Two things with one
name in one place is a tree nobody can navigate, and a product that quietly
appends "(2)" has made a decision the owner would have made differently. The
refusal names what is in the way, and `name` on the same call puts it back under
another one, so nobody is ever stuck with something they cannot get out of the
Trash.

**One deletion is one Trash entry.** Deleting a folder takes everything in it
under one moment, and the whole thing comes back together. Something further
down that the owner deleted separately is an entry of its own with an expiry of
its own: it does not come back when its folder does, and removing the folder for
good does not destroy it.

Which leaves one case: a thing whose folder is gone for good while it is still
recoverable. It is **restored to the root**, and the answer says so with
`moved_to_the_root`. Nothing in this product moves the owner's content without
saying it did.

## Keeping the previous version

Knowledge keeps history, and the conventions it keeps it by were settled an
epic before it existed, so that an application that wants history later does not
invent a second set.

**Fifty previous versions of one thing are kept** — a count and not an age. A
page edited twice a year deserves its history as much as one edited twice a day,
and "ninety days" would quietly throw away the whole history of everything the
owner works on slowly, which is most of what a personal knowledge base is for.

**Recovering an old version writes forward.** Putting one back is a change like
any other: it leaves a revision of what it replaced, so what was current a
moment ago is itself recoverable. History only grows, and the recovery is in it.
Rewinding would make "undo" the one operation in this product that destroys
work.

**A recovery carries `If-Match` for the object, not the revision.** A revision
never changes and has no version worth holding; what the caller has to be
holding is the page's. Otherwise recovering something read ten minutes ago would
discard an edit made five minutes ago — which is the case the guard exists for,
arriving through the one door that looks like it should be exempt.

**Revisions belong to the thing they are of.** Deleting it takes them into the
Trash with it, restoring brings them back, and removing it for good removes
them. A revision that outlived its page would be content the owner believes they
deleted.

## The door

**Everything but the five operations under *Operations* needs a credential**,
and absence is `unauthenticated`, never `not-found`. Which endpoints an instance
has is not a secret — the contract says so to anybody — so an address no
endpoint took is still `not-found` rather than a challenge, and a client can
tell "your credential is wrong" from "this instance is older than you think".

There are two credentials and the instance tells them apart itself:

- **A browser session**, in an `HttpOnly` cookie the instance sets at sign-in.
  It is a row on the server, so revoking one means something; the cookie holds a
  secret and nothing else, and no script on the page can read it.
- **`Authorization: Bearer <token>`**, for agents and for `pea`. A token belongs
  to one **agent access** — a named, revocable authorization the owner hands out
  — and the instance tells whose it is from the row it already holds. A token
  starts with `pea_` so that whoever finds one in a log or a shell history knows
  what they have found.

**A bearer token without `pea_` is an app's.** Where the instance runs its
built-in OAuth issuer (`PERSONALAFFE_PUBLIC_URL` is an HTTPS origin and no
external issuer is configured), a native app can sign the owner in with
Authorization Code and PKCE and send the access token it gets the same way:

```
Authorization: Bearer pat_…
```

That token is issued for the resource `https://workspace.example.com/api` with
the scope `personalaffe.api`, and it is accepted here and nowhere else. A token
issued for `/mcp` (scope `personalaffe.mcp`) is refused on `/api`, and an `/api`
token is refused on `/mcp`. Behind it is an ordinary agent access, named
`App <client name> (<hex>)`, with the permissions the owner chose on the approval
screen. It appears under **Settings → Android app** and, like any other, under
**Settings → Agent access**, where it is changed or revoked. Revoking it refuses
its next request. Access tokens last an hour,
and the refresh token rotates on every use. See
[Connecting the Android app](./operations.md#connecting-the-android-app).

On such an instance a refused `/api` request also says where to sign in
(RFC 9728). The body is the same `unauthenticated` problem document:

```
WWW-Authenticate: Bearer resource_metadata="https://workspace.example.com/.well-known/oauth-protected-resource/api", scope="personalaffe.api"
```

`error="invalid_token"` is added when a credential was sent. Without the
built-in issuer there is no such header and
`/.well-known/oauth-protected-resource/api` is `404`, and an app uses an agent
token instead.

The cookie's strictness follows the request's own scheme. Over HTTPS it is
`__Host-personalaffe_session`, bound to this host and to `/`; over plain HTTP it
is `personalaffe_session` without the prefix and without `secure`, because a
prefixed or `secure` cookie is not stored at all there and the first sign-in of
a new installation often happens over `http://127.0.0.1:8080/`. A session over
plain HTTP travels in the clear: put TLS in front of anything that is not a
trial ([`docs/operations.md`](./operations.md)).

### What every answer carries

Beside `Personalaffe-Version`, every answer this instance gives — the page, a
read, a download and every refusal — carries the headers that say what a browser
may do with it:

```
Content-Security-Policy: default-src 'self'; base-uri 'self'; object-src 'none';
  frame-ancestors 'none'; form-action 'self'; script-src 'self';
  style-src 'self' 'unsafe-inline'; img-src 'self' data: https:; font-src 'self';
  connect-src 'self'
X-Frame-Options: DENY
X-Content-Type-Options: nosniff
Referrer-Policy: no-referrer
Cross-Origin-Opener-Policy: same-origin
Permissions-Policy: accelerometer=(), autoplay=(), camera=(), …
```

`Strict-Transport-Security: max-age=31536000` is there too, **over HTTPS only**
and naming this host alone: over plain HTTP it would be ignored, and pinning an
installation that is still being reached at `http://127.0.0.1:8080/` is how an
owner is locked out of it an hour after installing it — the same reasoning the
cookie's prefix follows.

`style-src` admits `'unsafe-inline'` because the Markdown editor writes its own
stylesheets into the document at runtime, and `img-src` admits `https:` because
a knowledge page is the owner's Markdown and may point at a picture anywhere.
`script-src` admits neither, and `connect-src` is this instance and nothing else
([`SECURITY.md`](../SECURITY.md)).

### A browser write proves where it came from

A request that is authenticated **by the cookie** and is not `GET`, `HEAD` or
`OPTIONS` carries two things, or it is `forbidden`:

```
X-Personalaffe-CSRF: 1
Origin: https://workspace.example.com
```

The header is what no cross-site form can set; the origin is compared against
`PERSONALAFFE_PUBLIC_URL` when the operator has set one, and against the host
otherwise — the scheme is left out there, because behind a proxy that terminates
TLS the request arrives as `http` unless the proxy is trusted to say otherwise.

**A request carrying a bearer token never sees this check.** Nothing attaches
that header but the client that holds the token, so `pea` and an agent are
unaffected.

### Sign-in says nothing about why it failed

An instance with no owner, an address that is not the owner's and a password
that is not theirs are one answer, to the byte. Failed attempts are throttled
per address and per caller, in a fifteen-minute window, and a throttled attempt
answers exactly what a wrong one answers: telling a guesser they are being
throttled tells them they have found something worth guessing at.

**`second-factor` is the one exception**, and it says nothing the caller has not
already proved: they have the password. Without it a client could not tell "that
was wrong" from "now the code".

### The second factor

Optional, and off until the owner turns it on. It is a time-based one-time
password to RFC 6238 — SHA-1, six digits, thirty-second steps — which is what
every authenticator app on a phone already speaks; one step either side of now
is accepted, and **a code that has been used cannot be used again**, so a code
read over somebody's shoulder is not good for the rest of its thirty seconds.

Enrolling takes two operations. The first offers a secret and changes nothing;
the second confirms it with a code made from it and turns it on. A secret that
took effect the moment it was shown would lock the owner out of their own
instance on the day they mistyped it into the app — and the way back would be
the procedure on the server, for a mistake made in ten seconds. An offer nobody
confirms goes stale after fifteen minutes.

Turning it on issues ten **recovery codes**, shown once. They are for the day
the phone is lost: personalaffe has no mail server to send a link through, and
these are what stands between that and the procedure on the server. Each works
once, and `second_factor` at sign-in takes either kind — an authenticator's code
or one of these. Which one somebody has to hand is not the instance's business.

### What an agent may do

Agent access is **not a second human account and never becomes one.** It has no
password, no session and no way to sign in; what it has is a token and one
answer per application — `none`, `read` or `read_write`, for `scratchpad`,
`knowledge`, `tasks`, `files`, `bookmarks` and `long_term_memory`.

`read` reads and changes nothing; `read_write` includes deletion, which for
Scratchpad is permanent and for lasting content is into the Trash. `none` is
refused as `forbidden`.

**Everything under `/api/agents` and `/api/security`, and the session list, is
the owner's alone** — not by a permission that could be granted, but because no
permission for them exists. An agent that could issue a credential could issue
itself a better one. This includes an app signed in through the built-in issuer:
its token is an agent's, never the owner's. The refusal happens before the request body is read, so an
agent asking for one of these hears "not yours" rather than a remark about a
field it was never going to be allowed to send.

### Changing how the owner signs in

Every operation under `/api/security` that changes something asks for the
password again, however recently the caller signed in. A browser left open is
enough to take an instance over otherwise, and none of these should be one click
away from a screen somebody walked away from. It refuses with `forbidden` rather
than `unauthenticated`: the caller is signed in and stays signed in, and a
client that treated this as a dead session would sign them out over a typo.

Changing the password and turning the second factor off each **sign every other
browser out**. The point of changing a password is that whoever else was in is
now out.

## Operations

Six outside the door, and the rest behind it.

The six are held to carrying **no owner data, no credential, and nothing about
the host**: an instance on the public internet with nobody signed in answers
exactly these, and a test asserts their answers stay short and say nothing else.

Five of them are PERSONAL-E2's, and `GET /api/appearance` is the one added
afterwards — deliberately, and against the rule that everything after
PERSONAL-E2 is behind the door, because a browser tab and a sign-in screen are
drawn before anybody has signed in. What it gives away is a word the owner wrote about their
own installation and one of seven colours. A seventh is a decision somebody has
to make on purpose, and two tests are what make it one.

### `GET /api/version`

```json
{ "version": "0.0.0-dev" }
```

What this build calls itself: the tag it was cut from, or `0.0.0-dev` for a
build nobody released. It is the same string as the `Personalaffe-Version`
header. It exists outside authentication on purpose — a client asks it before it
knows whether its credential is any good, so that skew is reported as skew and
not as a refusal.

### `GET /api/health/live`

```json
{ "status": "live" }
```

200 while the process is running. **It touches nothing** — not the database, not
the disk. A database that has gone away is a reason to stop sending traffic and
not a reason to kill a healthy container, and a liveness check that is a second
database check turns every outage into a restart loop.

### `GET /api/health/ready`

```json
{ "status": "ready" }
```

200 when the database answers and carries the schema this build knows; 503 with
`{"status": "not-ready"}` otherwise. It asks the database every time rather than
remembering that the start went well.

The answer is a word. **Why** readiness failed goes to the instance's log at
warning, where the operator is — not to whatever can reach the port.

### `GET /api/setup`

```json
{ "required": true }
```

Whether this instance still needs its one-time setup. It is outside the door
because it has to be: a browser arriving at a fresh installation cannot sign in,
and something has to tell it to set up instead.

It is also the whole of what it says. **Who** the owner is, when they were set
up and what address they use are not in the answer — an instance on the public
internet answers this to whoever asks, and `required: false` is the most it will
ever tell them.

### `GET /api/appearance`

```json
{ "title": "Haus", "colour": "violet", "shape": "square",
  "updated_at": "2026-09-19T13:44:33.325357Z" }
```

What this instance is called and what its mark looks like
([The appearance](#the-appearance)). Outside the door, because the sign-in
screen and the browser tab are drawn before anybody has signed in. `title` is
`null` on an instance nobody has named, and it is plain text wherever it is
written out.

It is the whole of what it says. **Who** the owner is, when they were set up and
what address they use are not in the answer.

### `POST /api/setup`

```json
{ "email": "owner@example.com", "password": "correct horse battery staple" }
```

Claims an instance that has no owner, and answers `204`. **It works exactly
once**: a second attempt is `conflict`, whichever surface it comes from and
however many arrive at the same moment — the unique index on the owner's table
is what decides that, not a read taken a moment earlier.

`conflict` rather than `forbidden`, because nothing about the caller is wrong:
the instance is simply already somebody's. There is one owner, there is no
invitation and no second account, and an owner who has lost their password
recovers on the machine that runs the instance rather than through a second
account ([`docs/operations.md`](./operations.md), When the owner is locked
out).

The email address is the **login identifier** and nothing else: personalaffe
sends no mail, has no SMTP setting and needs none. A password is 12 to 200
characters and has no other rule — length, a slow hash and a throttle on failed
attempts are what protect one owner's workspace, and a character-class rule
mostly buys a short password with a digit stuck on the end.

Nothing comes back, and nothing about the password is ever readable again: what
is stored is an Argon2id value that carries the parameters it was made with, so
raising the cost later does not lock the owner out.

### `POST /api/session`

```json
{ "email": "owner@example.com", "password": "correct horse battery staple" }
```

Signs the owner in and answers `204` with the session cookie set. Wrong in any
way, it is `unauthenticated` and says no more than that.

With a second factor enrolled, the password alone answers `second-factor`, and
the same request is sent again with the code beside it:

```json
{ "email": "…", "password": "…", "second_factor": "123456" }
```

`second_factor` takes an authenticator's code or one of the recovery codes.

### `DELETE /api/session`

Ends the session this request came in on and takes the cookie out of the
browser — both names of it, because an instance that gained a TLS proxy after
somebody signed in over plain HTTP still has the other one in that browser.

A caller holding a token has no session to end and is told so: a token is
revoked where it was issued, and answering `204` would say something had been
taken away that is still working.

### `GET /api/session/lock`

```json
{ "enabled": true, "locked": false, "locks_at": "2026-09-21T12:05:00.000000Z" }
```

The state of this browser session's additional inactivity lock. It remains
reachable while locked and carries no workspace content. The server's clock is
authoritative; ordinary requests and status checks do not move `locks_at`.

### `POST /api/session/lock/activity`

An empty object reports a deliberate keyboard, pointer or touch interaction and
answers with the same state as `GET /api/session/lock`, including the new
`locks_at`. Reports are stored at most once every thirty seconds and extend the
deadline only while the valid session is still unlocked. A report at or after
the deadline answers `locked`; it cannot reopen the session.

### `POST /api/session/lock/unlock`

Send exactly one of the two proofs:

```json
{ "pin": "0042" }
```

```json
{ "password": "…" }
```

Either is checked only on the server. Success answers `204`, reopens only this
still-valid browser session and starts its deadline again. Password fallback
does not turn the PIN feature off. Wrong PIN and password attempts have
separate, persistent, owner-wide delays, so distributed attempts across tabs or
sessions do not gain a fresh budget and a guessed PIN cannot consume the
password recovery path. `throttled` carries the next usable time and a
`Retry-After` header. An expired or revoked base session is `unauthenticated`
and must sign in normally, including the second factor where configured.

While locked, all other protected operations — reads, writes, downloads,
exports, search and settings included — answer `locked`. Only this status,
activity (which remains locked), unlock and sign-out are admitted. Bearer agent
tokens have no browser session and remain governed only by their application
permissions; they cannot call these owner browser operations.

### `GET /api/me`

```json
{
  "kind": "owner",
  "email": "owner@example.com",
  "name": null,
  "permissions": { "scratchpad": "read_write", "knowledge": "read_write", "tasks": "read_write", "files": "read_write" },
  "since": "2026-09-13T12:00:00.000000Z"
}
```

Who the presented credential admits, and the cheapest way for a client to find
out that it still works — which is what both clients do with it. An agent
answers with its own name and exactly what it reaches, and `email` is `null`:
the owner's address is not an agent's to know.

### `GET /api/sessions`, `DELETE /api/sessions/{id}`, `DELETE /api/sessions`

Where this instance is signed in — with what each browser called itself, when it
began and when it was last used, and which one is asking — then ending one of
them, or all of them but this one. The list carries only sessions that still
admit somebody; an expired or revoked one is not a thing the owner can do
anything about.

### `GET /api/security`

```json
{
  "second_factor_enabled": false,
  "enrolled_at": null,
  "recovery_codes_remaining": 0,
  "recovered_at": null,
  "inactivity_lock_enabled": false,
  "inactivity_minutes": 5
}
```

The inactivity lock is off on new and upgraded instances. Its suggested
duration is five minutes, but the number alone does not turn it on. Nothing
about the PIN or its hash is ever returned.

### `PUT /api/security/inactivity-lock`

Turns the additional browser lock on, or changes its PIN and duration:

```json
{
  "enabled": true,
  "pin": "0042",
  "inactivity_minutes": 15,
  "current_password": "…"
}
```

The PIN is a string of exactly four to six ASCII digits, so leading zeroes are
part of it. The duration is a whole number from 1 through 1440 minutes. Once the
lock is on, `pin` may be omitted to retain the existing PIN while changing the
duration. Turning it off sends `enabled: false` and the current password; that
removes the stored PIN hash. Every change requires the current password and a
valid owner browser session. Agent tokens cannot read or change these settings.

### `POST /api/security/second-factor`

`{ "password": "…" }` → the offer, which is not yet in force:

```json
{ "secret": "JBSWY3DPEHPK3PXP", "uri": "otpauth://totp/personalaffe:owner%40example.com?secret=…" }
```

The URI is what a phone usually reads as a QR code; the secret is the same thing
for an app that is being typed into.

### `POST /api/security/second-factor/confirm`

`{ "code": "123456" }` → the ten recovery codes, shown once and never again. A
wrong code leaves the instance exactly as it was, and the offer still standing.

### `POST /api/security/second-factor/off`

`{ "password": "…" }` → `204`. The recovery codes go with it, and every other
browser is signed out.

### `POST /api/security/recovery-codes`

`{ "password": "…" }` → ten fresh codes. The old set stops working, because two
sets in force at once would mean a sheet of paper somebody threw away still
gets in.

### `POST /api/security/password`

`{ "current_password": "…", "password": "…" }` → `204`, and every other browser
signed out.

### `GET /api/agents`

Everything the owner has let in, revoked ones included — a revoked access still
names the agent everywhere it ever acted, and "what did I hand out" wants the
whole answer. Each carries its permissions, the head of its current token
(`pea_` and the characters after it, never the rest), when it was let in, when
its token was issued, and roughly when it was last used.

### `POST /api/agents`

```json
{
  "name": "the deploy agent",
  "permissions": { "scratchpad": "read_write", "knowledge": "read", "tasks": "none", "files": "none" }
}
```

`201`, with the access and **the token, which is in this answer and in no
other.** What the row keeps is a digest and the head; an owner who loses the
token reissues rather than recovers, which is the only honest thing a store of
digests can offer.

Names are unique, case-insensitively: two agents called the same thing are two
things nobody can tell apart at the moment of revoking one.

### `PATCH /api/agents/{id}`

`{ "name": …, "permissions": … }`, either or both. What is not sent is not
changed, and a change takes effect on the agent's next request.

### `POST /api/agents/{id}/token`

A new token, which is also how the old one stops working. There is one token
per access that works, and this is it.

### `DELETE /api/agents/{id}`

Shuts the agent out at once, and answers the access as it now stands. **A
timestamp, not a deletion**: the row stays and the list keeps it. Revoking a
revoked access changes nothing and is not an error.

### `GET /api/applications`

All four, their switches, and the caller's own permission in each. Behind the
door, and that is the whole of its access rule.

### `PUT /api/applications/{application}`

`{ "enabled": false }`, with `If-Match`. **The owner alone.** Answers the
application in its new state.

### `GET /api/scratchpad/entries`

`limit` bounds it, 1 to 1000, 200 by default. Newest capture first, with
`has_more` and **no cursor**, for the reason the Trash gives. Each item carries
its own `updated_at`, so the list alone is enough to pin or delete from without
a second read.

### `POST /api/scratchpad/entries`

`{ "text": "…", "pinned": false }`. `201` with `Location` and the `ETag` of what
was written, so pinning or deleting what was just captured needs no read in
between.

### `GET /api/scratchpad/entries/{id}`

One entry, with its `ETag`. An entry that was deleted or taken by a Cleanup is
`not-found` — never `deleted`, because nobody can have it back.

### `PUT /api/scratchpad/entries/{id}`

`{ "text": "…", "pinned": true }`, with `If-Match`. The text and the pin
together, and the answer carries the version the write produced. A write that
asks for what is already stored changes nothing and does not move `updated_at`
— the guard is still checked.

### `DELETE /api/scratchpad/entries/{id}`

Destroys it, with `If-Match`. `204`, and there is no way back. Read/write access
to the Scratchpad is the whole of the access rule; this is the one destruction
in this product an agent may make.

### `GET /api/scratchpad/cleanup`

The owner's alone. `{ "changed_before": "…", "count": 3 }`: how many unpinned
entries were last changed at or before `changed_before`, which is 30 days before
now. It destroys nothing.

### `POST /api/scratchpad/cleanup`

The owner's alone. `{ "changed_before": "…" }`, the moment the preview answered.
Destroys every unpinned entry last changed at or before it and answers
`{ "removed": 3 }`. A moment less than 30 days ago, or none, is `validation`.
There is no way back.

### `GET /api/files`

`folder` names one, and nothing names the top. Answers the folders and the files
in it, the `chain` from the top down to it, and how much room is left. **No
limit and no cursor**: this is one folder's contents, and the answer to a folder
with too much in it is another folder.

### `POST /api/files/folders`

`{ "name": "Reisen", "parent": null }`. `201` with the `ETag` of what was made.

### `PUT /api/files/folders/{id}`

`{ "name": "Reisen", "folder": null }`, with `If-Match`. Renames it, moves it,
or both; what is in it goes with it. `conflict` for a name already taken, for a
folder put inside itself, and for a tree that would be too deep.

### `DELETE /api/files/folders/{id}`

Into the Trash, with `If-Match`, and everything in it under one moment. `204`.

### `POST /api/files/content`

`name` is required and `folder` names where it goes. **The body is the file**
and `Content-Type` is the media type. `201` with `Location` and the `ETag` of
what was written, so renaming or deleting what was just stored needs no read in
between. `too-large` and `out-of-space` are the two refusals only this endpoint
and the one below can make.

### `GET /api/files/{id}`

One file's metadata, with its `ETag`. A file in the Trash is `404 deleted` with
`deleted_at` and `expires_at`.

### `PUT /api/files/{id}`

`{ "name": "…", "folder": "…" }`, with `If-Match`. Renames it, moves it, or
both. **Its address does not change**, and neither do the bytes.

### `PUT /api/files/{id}/content`

New bytes for the same file, with `If-Match`. The id, the name and the place
stay, so every link to it now answers with these. Nothing is kept of what it
replaced.

### `GET /api/files/{id}/content`

The bytes, as an attachment, behind the same door as everything else. The
address is the id, so a rename cannot break it.

### `DELETE /api/files/{id}`

Into the Trash, with `If-Match`. `204`. `pea trash restore files {id}` brings it
back, and only the owner can remove it for good.

### `GET /api/knowledge/pages`

The whole tree, flat: every page's title, place and version, and no bodies. **No
limit and no cursor** — a page of a tree is a shape nobody can draw a hierarchy
from, and what keeps it bounded is that it carries no Markdown.

### `POST /api/knowledge/pages`

`{ "title": "…", "parent": null, "markdown": "…" }`. `201` with `Location` and
the `ETag` of what was written. A page with a title and nothing under it yet is
a page.

### `GET /api/knowledge/pages/{id}`

One page with its Markdown, and its `ETag`. A page in the Trash is `404 deleted`
with `deleted_at` and `expires_at`.

### `PUT /api/knowledge/pages/{id}`

`{ "title": "…", "parent": "…", "markdown": "…" }`, with `If-Match`. The title,
the place and the body together. `conflict` for a title already taken among its
siblings, for a page put under itself, and for a tree that would be too deep.

### `DELETE /api/knowledge/pages/{id}`

Into the Trash, with `If-Match`, and everything under it — and its history —
under one moment. `204`.

### `GET /api/knowledge/pages/{id}/revisions`

What the page used to say, newest first: an id, the title it had, when it
stopped being current and who ended it. **Without the bodies**: fifty versions
of a mebibyte each is not a read anybody should make to see when something
changed.

### `GET /api/knowledge/pages/{id}/revisions/{revision}`

One of them, with what it said.

### `POST /api/knowledge/pages/{id}/revisions/{revision}`

Puts it back, with `If-Match` — **the page's version, not the revision's**.
Answers the page as it now is. What was current until now is a revision of its
own.

### `GET /api/knowledge/export`

Every page, as a zip of Markdown files, as an attachment. Read access to
Knowledge is the whole of the access rule.

### `GET /api/tasks/lists`

Every list, by name, with `open` and `all` beside it. The first thing a client
draws is which list has anything in it, and a count is cheaper than every task.

### `POST /api/tasks/lists`

`{ "name": "Einkauf" }`. `201` with the `ETag` of what was made. A name another
list already has is `conflict`.

### `PUT /api/tasks/lists/{id}`

`{ "name": "Einkäufe" }`, with `If-Match`.

### `DELETE /api/tasks/lists/{id}`

Into the Trash, with every task in it, under one moment. `204`.

### `GET /api/tasks/lists/{id}/tasks`

What is in it, **open and completed together**, in the owner's order. No limit
and no cursor: a personal list is one person's, and a page of a manually ordered
list is a page nobody can reorder from.

### `POST /api/tasks/lists/{id}/tasks`

`{ "title": "…", "description": "…", "due_on": "2026-09-14" }`. It goes at the
end. `201` with `Location` and the `ETag`.

### `GET /api/tasks/{id}`

One task, with its `ETag` and the neighbour it sits behind.

### `PUT /api/tasks/{id}`

`{ "list": "…", "title": "…", "description": "…", "due_on": "2026-09-14",
"completed": false, "after": "…" }`, with `If-Match`. All of it, because all of
it is one row.

### `DELETE /api/tasks/{id}`

Into the Trash, with `If-Match`. `204`. It comes back at the end of its list.

### `GET /api/search`

`q` is what to look for; `application` narrows it to one; `limit` bounds it, 1
to 100, 20 by default. Best match first. Only the applications the caller may
read **and the owner has switched on** are asked, and nothing in the Trash is
found.

### `GET /api/dashboard`

The tiles and what is in the ones being drawn. At most five rows each. No
parameters: it is one screen.

### `PUT /api/dashboard/tiles/{tile}`

`{ "shown": false }`, with `If-Match`. **The owner alone.** Answers the tile in
its new state with its new `ETag`.

### `GET /api/weather`

What it is doing where the owner said, with the place's `ETag`. Never refuses
because of the weather.

### `PUT /api/weather/place`

`{ "name": "…", "latitude": …, "longitude": …, "units": "metric" }`, with
`If-Match`; all empty clears it. **The owner alone.** Answers the weather there,
so setting a place and seeing it is one request.

### `GET /api/weather/places`

`q` is a place name; answers what a geocoder thinks it names, best first.
**The owner alone.** Empty where the provider did not answer or this instance is
not asking anybody.

### `PUT /api/appearance`

`{ "title": "Haus", "colour": "violet", "shape": "square" }`, with `If-Match`.
**The owner alone**, because the answer is public. An empty or whitespace
`title` is stored as none and the instance goes back to the product name.

### `GET /api/trash`

`application` narrows it to one; `limit` bounds it, 1 to 1000, 200 by default.
Newest deletion first. Only the applications the caller may read **and the
owner has switched on** are asked.

### `POST /api/trash/{application}/{id}/restore`

Puts one thing back. Needs read/write access to that application, the
application switched on, and the entry's `updated_at` in `If-Match`. `name` restores it under another name, for
the case where the place it came from is occupied — without it, an occupied
name is `conflict`. Answers where it landed:

```json
{ "application": "knowledge", "id": "0199f0c4-…", "name": "architecture",
  "where": "/notes", "moved_to_the_root": false }
```

### `DELETE /api/trash/{application}/{id}`

Removes one thing for good, bytes included. **The owner alone.** Takes
`If-Match` like the restore. 204, and there is no way back.

### `DELETE /api/trash`

Empties it, or one application's part of it with `application`. **The owner
alone.** A switched-off application is left out of an "empty everything" and
refuses an "empty this one". Answers `{ "removed": 7 }`.

### Anything else under `/api`

An address under the prefix that no endpoint took answers `not-found` as a
problem document, not the web application's `index.html`. A client asking for an
endpoint an older instance does not have gets JSON saying so, rather than a 200
of HTML it has to recognise.

### Saved link application permission

`bookmarks` is an application value in the switch and permission contracts.
The optional `permissions.bookmarks` field defaults to `none` when omitted.
Existing agent credentials gain no access when the database is upgraded; the
owner can explicitly grant `read` or `read_write` as for every other application.

### Private bookmark request context

Send `Personalaffe-Private: true` to include private bookmarks for that request.
Only that exact value enables the context; it does not grant application access.
Omission leaves private folders, descendants and retained private origins hidden,
including when reading deleted records. The context is never saved in a session
or token. Filtering happens before counting, sorting and pagination. All `/api`
responses carry `Cache-Control: private, no-store`, including error responses.

## Bookmarks

Bookmarks are plain-text titles and descriptions with an absolute HTTP(S) URL.
No endpoint fetches the target. `/api/bookmarks` lists and creates links;
`/api/bookmarks/{id}` reads, replaces or recoverably deletes one. The parallel
`/api/bookmarks/folders` and `/api/bookmarks/folders/{id}` routes manage their
independent tree. Both lists accept `offset` and `limit` (1–500, default 100)
and return `next_offset` until the whole visible collection has been read.

A link request carries `title`, `url`, `description` and nullable `folder`.
A folder request carries `name`, nullable `parent` and `private`. Responses
include timestamps and effective privacy. PUT and DELETE require `If-Match`;
a stale version is `stale` (412), a hidden ID is `not-found`, and a visible
deleted ID reports `deleted`. The app switch and permission guard every route.

Folder deletion sets aside the subtree under one deletion timestamp. The shared
Trash restores its needed ancestors and the entries deleted with it; separate
deletions stay separate. If ancestors were removed, restore reports movement to
the root. Private origin is retained before ancestors disappear, so restoration
never makes previously private deleted content public. Permanent removal remains
owner-only; expiry runs even with the application disabled.

### Favorites and explicit openings

`PUT /api/bookmarks/{id}/favorite` takes `favorite` and nullable `after` (another
visible favorite ID, or null for first) and requires `If-Match`. Moving one
favorite normally changes only its version. The order survives reloads and is
independent of opening frequency.

`POST /api/bookmarks/{id}/open` takes a fresh `event_id` for each deliberate
opening. Retrying the same ID has no effect. It requires write access but no
content version, and never changes the bookmark's version. Clients keep a normal
HTTP(S) link and send this request without making navigation depend on success.
Reads, previews and searches never record openings.

`GET /api/bookmarks/dashboard` returns `favorites`, `frequent` and `recent`, up
to `limit` each (1–100, default 12), plus `has_more_favorites`. Frequent excludes
favorites and sums the current UTC day plus the preceding 29 calendar days;
ties use the latest opening and then stable ID. Privacy, deletion and app
permissions filter every section. Old daily aggregates are removed by the normal
retention sweep. Compact event-ID receipts remain until their bookmark is
permanently removed, so a delayed retry cannot count a past opening again.

### Searching saved links

The bookmark list accepts `q`, `folder` (including descendants), `favorites=true`,
`unsorted=true`, and `sort=rank|title|updated|created`. Folder and Unsorted filters
are mutually exclusive. Words use the workspace search's prefix/all-words rules;
titles, descriptions, URL components and the current folder path participate.
A saved URL such as `https://docs.example.com/user-guide` matches `exam guide`.
The same results participate in `/api/search`, with an optional `target_url`
for a direct link; `id` remains the stable editing address.

Folder paths are composed from current rows during the search rather than copied
into the link index, so renames and moves take effect immediately. The privacy
predicate is shared with ordinary reads and runs before ranking and limits.

The home dashboard also carries a `bookmarks` section: up to five visible links,
favorites in manual order followed by frequently opened nonfavorites. The section
is null when its tile is hidden or the application is unavailable. Private links
require the same explicit request header as bookmark lists.

### Browser bookmark HTML

`POST /api/bookmarks/import/preview` accepts `{html, folder, preview_hash:null}`
and returns counts, rejected-entry reasons and `preview_hash`. It needs bookmark
write permission. `POST /api/bookmarks/import` accepts the same HTML and target
with that hash to confirm. Visible collection changes, a changed file or a
changed private context invalidate the plan. Import rechecks visibility and
writes atomically under the bookmark transaction lock. Reported invalid links
are excluded from the confirmed plan; no existing content is overwritten.

Limits are 2 MiB of UTF-8 HTML, 5,000 links/folders including rejected entries,
32 folder levels, 128 HTML wrapper levels, and 100,000 visible entries in the
existing collection. The JSON request envelope is limited to 13 MiB to allow
escaped HTML. Exact duplicates in one destination folder are skipped. Comparison
normalizes only scheme, host and default port; path, query and fragment retain
their original spelling. Matching visible folders are reused on repeat imports.

`GET /api/bookmarks/export?folder=ID&include_private=false` returns `{html,
bookmarks, folders, warning}`. The folder is optional. Private export needs both
`include_private=true` and `Personalaffe-Private: true`; active private context
alone still exports only public entries. Deleted content is excluded. Select a
smaller subtree if an export exceeds 5,000 entries or 2 MiB.

Browser HTML preserves titles, URLs, descriptions and folder hierarchy. It loses
private markings, favorites, tags and reading status, is unencrypted, and does
not replace a backup. Reimport private exports into a private destination.

### Bookmark tags

Bookmark responses include `tags`; create/edit accepts an optional string array.
Omitting it on an edit preserves the current set; `[]` removes every tag. Names
are trimmed and lowercased, duplicates ignore case, and the stored order is
stable. A bookmark or filter accepts at most 32 names of 1–64 characters without
control characters. Blank names are refused. Existing rows start with no tags.
Tag edits use the bookmark's ordinary version and survive Trash/restore.

`GET /api/bookmarks/tags` returns `{name,count}` suggestions from visible live
bookmarks only. `GET /api/bookmarks?tag=work&tag=research` requires both tags and
combines with search, folder, unsorted and favorite filters before pagination.
Tag names also participate in local and global word-prefix search; changes are
visible immediately. Tags do not change private visibility or favorite order.

### Reading list

`read_later` on create/edit marks a bookmark for later; omitted on edit preserves
its status. Responses carry `read_later` and nullable `read_later_at`. Repeating a
mark preserves the existing queue time. `GET /api/bookmarks?read_later=true`
combines with tags, search and folder filters; `sort=reading` orders queue time
newest first, then ID. The bookmark dashboard includes a bounded `read_later`
preview and visible `read_later_count` under the same privacy transaction.

`PUT /api/bookmarks/{id}/reading` takes `{read_later,queued_at:null}` and an
`If-Match` version. Marking read leaves the bookmark, folder, tags and favorite
intact. Undo can restore the old `queued_at` while holding the version returned
by mark-as-read; that time must lie between creation and now. Opening a bookmark
never changes reading status. Deletion/recovery preserves its queue time.

`GET /api/bookmarks/duplicates` groups only visible active links using the
conservative import URL key: scheme/host/default-port normalization, preserving
path case, query order, fragments and escapes. No target is fetched. `limit`
is 1..50 groups (default 20), `offset` pages groups; `url` selects one group
and `member_offset` pages its copies, 50 at a time. Both next offsets are
returned explicitly. URL lookup also returns a single existing copy for an
inert add-form hint. Review is limited to 100000 visible links.

`POST /api/bookmarks/duplicates/cleanup` takes `{keep, remove:[{id,updated_at}]}`
and the keeper's reviewed `If-Match`. It checks all selected versions and
visibility before moving 1..100 distinct same-URL copies to Trash atomically.
The keeper is untouched; no metadata or statistics are merged. Each deleted
copy retains its own data for restoration; its statistics disappear only upon
expiry or permanent deletion. Hidden copies do not influence public group
counts or hints. A conflict requires reviewing the selection again.

Knowledge search can be scoped with `GET /api/search?q=...&application=knowledge&within=<page-id>`.
The optional `within` includes the named page and its non-deleted descendants;
filtering happens before ranking and the result limit. Using `within` without
`application=knowledge` returns validation status 400. An absent or deleted
root yields no matches. Existing application permissions and switches apply.

`GET /api/knowledge/pages/{id}/backlinks` returns a `TreeResponse` containing live
pages with stable Markdown links to the target. It requires Knowledge read
access and a live target. `PUT /api/knowledge/pages/{id}/pin` accepts
`{"pinned":true}` (or false), requires Knowledge write access, and returns the
page with its persisted `pinned` flag. Pinning does not change the content version
or create a revision. Page and tree responses include `pinned`.

## Long Term Memory

The application switch and permission are named `long_term_memory`. Existing
agent grants default to `none`. Use `read` for recall or `read_write` for
capture, updates and recoverable deletion. See the [Long Term Memory guide](long-term-memory.md)
for agent setup and session review.

| Request | Result |
| --- | --- |
| `POST /api/memory` | Create an entry from `key`, `title`, `body`, `tags` and `sources`. Returns the entry and an ETag. |
| `GET /api/memory?q=backup&tag=retention` | Search active entries. Optional filters include exact `key` and `tag`. Page with `limit` and `offset` while `has_more` is true. |
| `GET /api/memory/{id}` | Read the full entry, source references and ETag. |
| `PUT /api/memory/{id}` | Replace the record using its original key and the ETag in `If-Match`. |
| `DELETE /api/memory/{id}` | Move an entry to Trash using `If-Match`. Restore it through the ordinary Trash route with application `long_term_memory`. |
| `GET /api/memory/stats` | Read allocated database bytes, counts and UTF-8 title/body bytes for active and trashed entries, and the five largest active entries. The dashboard returns this object as `long_term_memory` when the tile is shown and accessible. |

For example, send this record to `POST /api/memory` to capture a decision:

```json
{
  "key": "operations/backup-retention",
  "title": "Production backup retention",
  "body": "Keep nightly production backups for 30 days.",
  "tags": ["backup", "retention"],
  "sources": ["Ops session, 2026-12-01"]
}
```

A new key returns 201. Replaying the same content under the same key returns
200 with its existing ID and version. Different content for an active key
returns 409. A key held by an entry in Trash returns 404 with the `deleted`
problem, so restoring that entry keeps its original ID. Search by key and read the record before updating it. A stale
update returns 412. Memory bodies can hold up to 64 KiB of UTF-8 text.

MCP exposes the same operations through `create_memory`, `search_memories`,
`read_memory`, `update_memory`, `delete_memory` and `read_memory_stats`.
Send a record under the tool's `body` argument. For an update or deletion, send
the previous read's `etag` as `if_match`.
