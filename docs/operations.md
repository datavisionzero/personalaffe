# Running an instance

One application container and one PostgreSQL, beside two volumes that are the
whole of what has to be backed up. Nothing else: no other affe product has to be
running, no message broker, no object store, no mail server.

What it wants from the machine it runs on is Docker, somewhere to keep two
files, and a name in DNS pointing at it. **It terminates no TLS and asks for
none** — the proxy you already run does that, and
[Behind a reverse proxy](#behind-a-reverse-proxy) is a worked configuration for
one, end to end.

## From nothing to a working instance

Seven steps, in order. None of them is guessed and none of them needs anything
this repository has and you do not; the whole of what you provide is a password,
a certificate and a name.

### 1. The password, and the file it goes in

Everything an operator sets is `deploy/.env`, beside the Compose file. Copy the
example — it lists every variable with its default and what it is for — and set
the one value that has none.

```sh
cp deploy/.env.example deploy/.env
openssl rand -base64 33          # put it after POSTGRES_PASSWORD= in that file
```

**No secret in this product has a default.** An instance whose database password
is missing does not start with a weak one; it stops, before it opens a socket,
with a line saying which variable and why. That is the same answer for every
variable below.

### 2. The image

A release publishes one, and naming the version is the whole step:

```sh
# in deploy/.env
PERSONALAFFE_IMAGE=ghcr.io/datavisionzero/personalaffe:0.1.0
```

[`docs/install.md`](install.md) is that route from beginning to end, and it
assumes no checkout at all. From a checkout, the image is built rather than
pulled, which is what the Compose file's default means:

```sh
docker build -f deploy/Dockerfile -t personalaffe:local .
```

### 3. Up, and waited for

```sh
docker compose -f deploy/docker-compose.yml up -d --wait
```

`--wait` and not `-d` alone. Without it the command returns when the containers
have been *started*, which is before PostgreSQL has accepted a connection and
before the migrations have run — and an operator reading "done" then curls a
port that answers nothing. With it, the command waits for the health check that
is already in the Compose file and comes back non-zero if the instance never
becomes ready, which is what makes this line safe to put in a script.

The application waits for PostgreSQL to be healthy, then checks the file storage
root, then applies any pending migrations, and only then serves. An instance
that could not do one of those does not start and says which in its log.

```sh
curl http://127.0.0.1:8080/api/health/ready     # {"status":"ready"}
curl http://127.0.0.1:8080/api/version
```

**The port is on loopback and that is deliberate.** `PERSONALAFFE_PORT` is the
whole left half of the published port, so the default `127.0.0.1:8080` binds
there and nowhere else: a reverse proxy on the same machine reaches the
instance, and the internet does not reach it except through that proxy. There is
no step below that changes this.

### 4. The proxy in front of it

The proxy is yours, the certificate is yours, and
[Behind a reverse proxy](#behind-a-reverse-proxy) is a configuration that works
for one of them and says what the other would differ in. Put it in place and
confirm that the name resolves and the certificate is valid before going on:

```sh
curl -sS https://workspace.example.com/api/health/ready
```

### 5. Tell the instance about the proxy

`X-Forwarded-For` is a header any client can write, so nothing is believed until
you name the proxy. Two lines in `deploy/.env`, and then the containers are
recreated with them:

```sh
PERSONALAFFE_TRUSTED_PROXY=all                            # see below
PERSONALAFFE_PUBLIC_URL=https://workspace.example.com
```

```sh
docker compose -f deploy/docker-compose.yml up -d --wait
```

**Before claiming it, not after.** The throttle on failed sign-ins is built on
the caller's address, and an instance that believes nothing counts every attempt
against the proxy — which is one address for everybody. `all` is what belongs
here when the port is on loopback: the proxy is then the only thing that can
reach the instance, so whoever connects *is* the proxy.

### 6. Claim it

A fresh instance belongs to nobody, and the first thing done with it is the
one-time setup: an email address, which is the login identifier and nothing to
do with sending mail, and a password of at least twelve characters. Open
`https://workspace.example.com/` and it asks; from a terminal it is one request:

```sh
curl -X POST https://workspace.example.com/api/setup \
  -H 'content-type: application/json' \
  -d '{"email": "owner@example.com", "password": "correct horse battery staple"}'
```

**It works exactly once.** There is one owner, there is no second account, and a
second attempt is refused. An owner who has lost their password gets back in
through the machine this runs on, below; there is no password-reset mail,
because there is no mail.

Sign in, and — if you want one — enrol a second factor on the security screen.
It is optional, the recovery codes it gives you are shown once, and
[When the owner is locked out](#when-the-owner-is-locked-out) is what stands
behind both.

#### Locking an inactive browser

The Security screen can also put an optional PIN lock in front of a browser
after 1 to 1440 minutes without deliberate keyboard, pointer or touch activity.
It is **off by default**, including after an upgrade. Turning it on takes a
four- to six-digit PIN, its confirmation, a duration and the current password.
Leading zeroes are part of the PIN. The same screen changes the duration or
PIN, or turns the feature off; each change asks for the current password.

This is an extra boundary inside a still-valid browser session, not another
account and not a replacement for normal sign-in. Background refreshes do not
keep it open. Reloading, opening a direct link, suspending the computer or
restarting the instance does not bypass it. Tabs sharing one browser session
share its state, while another signed-in browser unlocks separately. If the
underlying session expires or is revoked, the owner signs in normally again,
including the second factor where one is enabled.

The lock screen accepts the PIN or, if the PIN is forgotten, the current
password. Password fallback unlocks only that browser session; it does not turn
the feature off. Repeated wrong attempts are delayed. The PIN is checked on the
server and is stored only as a slow salted hash. Its configuration and current
session state are part of the database, so normal backup and restore carry them
with the rest of the owner's security material.

Agent access is deliberately separate. `pea` and other callers holding an
agent token continue according to their per-application permissions and never
receive a PIN prompt. They still cannot read or change Security settings or
unlock an owner browser.

### 7. Switch the applications on, and let an agent in

Four switches in Settings — Scratchpad, Files, Knowledge, Tasks — each of which
takes its application out of the web application, the API, the CLI, the search
and the home page while it is off. Retention keeps running regardless; switching
something off never quietly erases what has not expired.

Agent access is on the same screen: a named, revocable authorization with no
access, read access or read/write access **per application**. It is issued once
and shown once, it is not a second human account, and it cannot issue
credentials, change security settings, empty the Trash or reset the instance.
[`docs/cli.md`](./cli.md) is what to do with one.

### Proving it, from outside

```sh
scripts/smoke.sh https://workspace.example.com
```

Ten checks against the address an owner actually uses, and every one of them
is an operation that answers before anything has authenticated: that the API
answers and says what it is, that liveness and readiness both answer, that the
door in front of everything else is shut, that a body the reader cannot make
sense of is refused as the document the contract promises rather than as a bare
status, that every answer carries the headers that say what a browser may do
with it — which is the check that catches a proxy in front of this instance
stripping them — that the web application is served from the same origin, that an unknown
address under `/api` is still an API error and not the page, that the contract
the instance serves is the one that is checked in, down to everything but the
version in it — which is the instance's own and is asked for by name, and that `pea` — built there
and then from that document — reports the same version the browser reads. It
writes nothing into the repository and needs no credential; the two malformed
bodies it sends are refused while the reader is still parsing them, so neither
can claim an instance that has no owner.

## When the owner is locked out

The password is gone, the phone with the authenticator on it is gone, and the
recovery codes are on a piece of paper nobody can find. **personalaffe sends no
mail**, so there is no link to click and no address to send one to. What stands
where that would be is a verb on the machine this runs on:

```sh
docker compose -f deploy/docker-compose.yml exec -T personalaffe \
  personalaffe recover-owner --password-file -
```

It reads the new password from standard input, which is what `-` means. Type it,
press Enter, then Ctrl-D. **It is never an argument**: an argument stands in the
shell history of the machine you are standing at, which is the one machine a
locked-out owner is least able to clean up afterwards. A file works too, if the
password is already in one:

```sh
docker compose -f deploy/docker-compose.yml exec -T personalaffe \
  personalaffe recover-owner --password-file /run/secrets/new-password
```

It answers what it did, and what it did is exactly this:

| | |
| --- | --- |
| The password | replaced with the one you gave it |
| The second factor | turned off, and the recovery codes with it |
| Every signed-in browser | signed out |
| Agent access | **untouched** |
| Everything in the workspace | **untouched** |

A new password alone would be no use behind an authenticator that is in a river,
which is why the factor goes too — sign in and enrol one again if you want one.
This is a way back in and not a reset: nothing the owner stored is touched, and
no agent is shut out.

Nothing was changed if it refuses: a password under twelve characters, an
instance nobody has claimed, or a database this build has not migrated each stop
it before it writes anything.

**Its authorization is that you are standing at the machine**, and that is the
whole of it. There is no endpoint, no permission and no token that reaches this —
whoever has the host has the database, which is the same authorization
`pg_dump` has. The owner is shown afterwards, on their security screen, that a
recovery happened and when: a recovery nobody performed is a recovery somebody
else performed.

## The two health checks

`/api/health/live` says the process is running and touches nothing else.
`/api/health/ready` says the database answers and carries the schema this build
knows. Compose's healthcheck uses readiness, not liveness: a container reporting
healthy with no database would be a container nothing is watching.

Neither carries owner data or anything about the host. **Why** a readiness check
failed is in the instance's log at warning, where the operator is.

## Connecting a remote MCP client

Personalaffe handles client registration, browser sign-in, permission approval and
token renewal in the workspace itself. Remote MCP is available when
`PERSONALAFFE_PUBLIC_URL` is set to the workspace’s public HTTPS origin, for
example `https://workspace.example.com`. Use the trusted proxy configuration
above when terminating TLS at a reverse proxy. After changing the environment,
run `docker compose up -d --wait`.

Enter the same URL, including `/mcp`, in each client:

| Client | Connect |
| --- | --- |
| ChatGPT (web) | Add a custom MCP server in developer mode. Enter `https://workspace.example.com/mcp`, choose OAuth and select Client ID Metadata Document (CIMD) if prompted. Leave the client ID and secret empty. Create the plugin and connect it. |
| Claude (web or Desktop) | Add a custom web connector for `https://workspace.example.com/mcp`. Choose **OAuth** and **Claude’s OAuth client (CIMD)**, then connect. Claude’s cloud must be able to reach the address over HTTPS on port 443. |
| Claude Code | Run `claude mcp add --transport http personalaffe https://workspace.example.com/mcp`. Then run `claude mcp login personalaffe` or authenticate from `/mcp`. |
| Codex | Run `codex mcp add personalaffe --url https://workspace.example.com/mcp`. Follow the browser prompt. To authenticate again, run `codex mcp login personalaffe`. |

Sign in with the workspace owner account, check the client and callback on the
approval screen, then choose the application permissions. Each approval creates
a named agent grant. Use **Settings → Agent access** to change its permissions
or revoke it. The next tool request uses the current permissions. To check a new
connection, call `read_me`.

A client discovers the issuer through
`/.well-known/oauth-protected-resource/mcp`. The built-in issuer publishes its
configuration at `/.well-known/oauth-authorization-server` and uses
Authorization Code with PKCE S256. For the four clients above it reads the
vendor’s published client metadata and checks the requested callback against
that document. The token exchange uses the public-client method (`none`).
Other clients can use dynamic registration at the advertised registration
endpoint with `none`, `client_secret_basic` or `client_secret_post`.
[ChatGPT connector authentication](https://developers.openai.com/plugins/build/auth) ·
[Claude Desktop connector setup](https://support.claude.com/en/articles/11175166-get-started-with-custom-connectors-using-remote-mcp).

**Upgrading from v0.7.0.** Existing installations with all three external
issuer settings configured keep using that issuer. To switch, remove
`PERSONALAFFE_MCP_ISSUER`, `PERSONALAFFE_MCP_SUBJECT` and
`PERSONALAFFE_MCP_AGENT_ID`, keep the public HTTPS origin, recreate the
service and reconnect the clients to the same MCP URL.

The tools cover Scratchpad, Knowledge and revisions, Tasks and lists, Files,
Bookmarks, Search, Trash restore, Dashboard, Weather and instance information.
The tool schemas describe their arguments. For example, `capture_entry` accepts
`{"body":{"text":"Buy coffee","pinned":false}}`. Reads return workspace data
under `data` and the entity tag under `etag` when available. Supply that tag or
the previously read `updated_at` as `if_match` on guarded writes. Private
bookmarks require an explicit `private_bookmarks: true` on each relevant call.
Binary uploads take `data_base64`. Downloads and Knowledge ZIP exports return
embedded binary resources. The MCP binary transfer limit is 8 MiB per call. Larger files can be streamed through `pea`.

For agent memory tools and examples of capturing or recalling a topic, see
the [Long Term Memory skill guide](long-term-memory.md).

## Connecting the Android app

The Android app reaches the workspace through the REST API under `/api`. It
connects in one of two ways, depending on the instance. **Settings → Android
app** works out which one applies, walks through it, and lists the connected
phones with a button to disconnect each one.

**Sign-in with the workspace (HTTPS and the built-in issuer).** This works when
`PERSONALAFFE_PUBLIC_URL` is the public HTTPS origin and none of the three
`PERSONALAFFE_MCP_*` variables is set. These are the same conditions as for
remote MCP above. Enter the workspace address in the app, for example
`https://workspace.example.com`. The app opens the workspace in the browser.
Sign in as the owner, check the client name and callback on the approval
screen, choose the application permissions, and allow access. The browser then
returns to the app.

What happens underneath, for app developers:

- A refused `/api` request answers with `WWW-Authenticate: Bearer
  resource_metadata=".../.well-known/oauth-protected-resource/api"`. That
  document names the issuer, whose configuration is at
  `/.well-known/oauth-authorization-server`.
- The app registers once at the registration endpoint as a public client
  (`token_endpoint_auth_method: none`). Its callback may be a private-use URI
  scheme as in RFC 8252 §7.1: reverse DNS with at least one dot, lower case and a
  single slash, such as `com.personido.android:/oauth/callback`. The callback is
  compared exactly. Only public clients may register such a scheme.
- Authorization Code with PKCE S256, with `resource=https://workspace.example.com/api`
  and `scope=personalaffe.api` on the authorization and token requests. A token
  for `/mcp` is never accepted on `/api`, and the other way round.
- Access tokens last an hour. Every refresh rotates the refresh token and
  renews the sign-in for `PERSONALAFFE_APP_SIGN_IN_DAYS` (90 days by default)
  from that moment. An app that is used stays signed in; one that is not used
  for that long has to ask again. Presenting a refresh token that was already
  used ends the whole sign-in and revokes its agent access.

Each approval creates an agent access named `App <client name> (<hex>)`. It is
listed under **Settings → Android app**, where it can be disconnected. Change its
permissions under **Settings → Agent access**. A revocation
takes effect on the app's next request. The app never gets the owner's rights:
everything under `/api/agents`, `/api/security` and the session list stays
refused to it.

**Pairing code (no HTTPS, or an external issuer).** On an instance reached over
plain HTTP, for example on the LAN, or one that uses an external issuer
(`PERSONALAFFE_MCP_ISSUER` set), the app uses an agent token. Under **Settings →
Android app**, name the phone, choose what it may reach and select **Show pairing
code**. That creates an agent access named `App <phone name>` and shows a QR code
with the instance address and the token, as JSON:
`{"url":"http://192.168.1.20:8080","token":"pea_…"}`. Scan it in the app to pair.
The address is the one the browser used to open the screen. The code is shown
only once and carries the token in the clear, so show it only to the device you
are pairing. If the scan fails, the same screen shows the address and the token
to type in. Where sign-in is available, pairing is offered as the second way in.

The screen recognises a phone by the `App ` at the start of an agent access's
name. Other agent accesses do not appear there, and Agent access shows no
pairing code.

## What it reads

The instance reads these variables in one block before it opens a socket — so a value it will not accept stops the start with the one line that
names the variable, rather than with a stack trace out of the first request. The
fourth column is that line, minus the ` The instance will not start.` every one
of them ends with.

| Variable | Default | What it is | When it is wrong |
| --- | --- | --- | --- |
| `ConnectionStrings__Postgres` | — | **Required.** The database. Never written to a log: what is printed is the same string with every credential replaced by `***`. | `… is not set. It is the PostgreSQL this instance keeps its data in, for example Host=db;Port=5432;Database=personalaffe;Username=personalaffe;Password=…`, or `… names no host.` — and never the value. |
| `PERSONALAFFE_STORAGE_ROOT` | `/var/lib/personalaffe/files` in the image | Where the owner's files go. Must be writable by the user the container runs as, and must not be under the static web root. | `… is not a usable path.` A path that is fine but unwritable is caught a moment later, by the check at startup, which names the path and the variable. |
| `PERSONALAFFE_MAX_FILE_MIB` | `64` | Whole mebibytes, 1 to 1048576. How large one stored file may be. | `… is a whole number of mebibytes.`, `… is between 1 and 1048576 MiB.`, or `… is larger than PERSONALAFFE_MAX_STORAGE_MIB, so no file could ever be stored.` |
| `PERSONALAFFE_MAX_STORAGE_MIB` | `5120` | Whole mebibytes, 1 to 1048576. How much the Files application may store in all, what is in the Trash included. Must not be smaller than the per-file limit. | The same two lines, about this variable. |
| `PERSONALAFFE_TRASH_RETENTION` | `30` | Whole days, 1 to 3650. How long deleted knowledge pages, tasks, lists, files and folders stay recoverable. See below. | `… is a whole number of days.` or `… is between 1 and 3650 days.` |
| `PERSONALAFFE_WEATHER` | `on` | `on` or `off`. Whether this instance asks anybody outside it about the weather. Off disables weather requests. See below. | `… is on or off.` |
| `PERSONALAFFE_WEATHER_FRESHNESS` | `15` | Whole minutes, 1 to 1440. How long a reading is held before the provider is asked again. | `… is a whole number of minutes.` or `… is between 1 and 1440 minutes.` |
| `PERSONALAFFE_CHAT_TOKEN` | unset | The Inference Token the chat sends with every request to its language model. Unset, there is no chat and nothing the owner writes leaves the instance. Never printed. See [the chat](./chat.md). | — |
| `PERSONALAFFE_CHAT_URL` | `https://inference.hetzner.com/v1` | The OpenAI-compatible API the chat talks to. HTTPS, or plain HTTP to this machine only. | `… is the https address of an OpenAI-compatible API, such as https://inference.hetzner.com/v1.` |
| `PERSONALAFFE_CHAT_MODEL` | `zai-org/GLM-5.3` | The model, by the provider's name for it. It must call tools. | — |
| `PERSONALAFFE_CHAT_REASONING` | unset | `none`, `minimal`, `low`, `medium`, `high`, `xhigh` or `max`: how long the model reasons before answering. Unset is the model's own default. | `… is one of none, minimal, low, medium, high, xhigh, max, or unset for the model's own default.` |
| `PERSONALAFFE_TRUSTED_PROXY` | unset | Which peers may speak for the caller: an address, a CIDR network, a comma-separated list of either, or `all`. Unset, nobody may. See below. | `…: 10.0.0.999 is neither an IP address nor ``all``.`, or `… neither a CIDR network nor ``all``.` for an entry with a `/` in it. |
| `PERSONALAFFE_PUBLIC_URL` | unset | Where this instance is reached, like `https://workspace.example.com`. Sets the origin for browser writes. Required for MCP discovery and audience validation. | `… is workspace.example.com, which is not an address this instance can be reached at: scheme and host, like https://workspace.example.com.` |
| `PERSONALAFFE_MCP_ISSUER` | unset | Exact HTTPS issuer from the OAuth provider’s OIDC discovery document. Optional compatibility mode for an existing external issuer. Leave all three MCP variables empty to use the built-in issuer. | `… must be the exact HTTPS issuer URL.` |
| `PERSONALAFFE_MCP_SUBJECT` | unset | The permitted user’s stable, case-sensitive access-token subject (`sub`). | `… must be the permitted user's subject identifier.` |
| `PERSONALAFFE_MCP_AGENT_ID` | unset | UUID of the workspace agent whose permissions apply to MCP calls. | `… must identify the local agent access granted to MCP.` |
| `PERSONALAFFE_APP_SIGN_IN_DAYS` | `90` | Whole days, 1 to 3650. How long an app signed in through the built-in issuer stays signed in without being used. Every refresh renews it. See [Connecting the Android app](#connecting-the-android-app). | `… is a whole number of days.` or `… is between 1 and 3650 days.` |
| `PERSONALAFFE_LOG_LEVEL` | `Information` | `Verbose`, `Debug`, `Information`, `Warning`, `Error` or `Fatal`. | `… is "chatty", which is not a level. It is one of: …` |

Two more are read by the Compose file rather than by the instance, and mean
nothing to a `docker run` that does not use it:

| Variable | Default | What it is |
| --- | --- | --- |
| `PERSONALAFFE_PORT` | `127.0.0.1:8080` | The whole left half of the published port, so an address in front of it binds there and nowhere else. |
| `PERSONALAFFE_IMAGE` | `personalaffe:local` | The image this instance runs. There is no published release yet, so the default is what a local `docker build` produces. |

Overriding any of them is a line in `deploy/.env` followed by
`docker compose -f deploy/docker-compose.yml up -d --wait`.

**This table is checked rather than maintained.** A variable the code reads and
this table does not list, or the other way round, fails
`TheVariablesAreDocumentedTests` in the unit suite — along with the same
comparison against `deploy/.env.example` and against the environment the Compose
file passes through. A document nobody can run is not a document an operator can
trust.

## What the environment does not decide

There is a twelfth variable, and it is not in the table above because setting it
does nothing an operator can observe: `ASPNETCORE_ENVIRONMENT`. The image never
sets it, so it is `Production`.

**That is not free, and it was not always true.** ASP.NET Core decides a handful
of things by that name, and one of them was wrong in every build this product
had shipped before PERSONAL-70. `RouteHandlerOptions.ThrowOnBadRequest` defaults
to on under `Development` and off everywhere else, and off means a request body
the reader cannot bind is answered by the framework itself — an empty `400`,
before the one place that writes a problem document is ever reached.
[`docs/api.md`](./api.md) opens with "every refusal is one document"; two of them
were a bare status. No test could see it, because a test host runs as
`Development`, so five suites asserted a contract that held only in the
configuration nobody installs.

Both defaults that key off the name are pinned in `Program.cs`:

| What the framework decides by the name | Left to it | Here |
| --- | --- | --- |
| `RouteHandlerOptions.ThrowOnBadRequest` | on under `Development`, off elsewhere | **on**, so a body that cannot be bound is `unknown-field` or `validation`, as the document [`docs/api.md`](./api.md) describes |
| `ServiceProviderOptions.ValidateOnBuild` and `ValidateScopes` | on under `Development`, off elsewhere | **on**, so a service graph this instance cannot build refuses the start, and a scoped service captured by a singleton is a refusal rather than a database connection that lives as long as the process |

`TheEnvironmentDecidesNothingTests` starts an instance as `Production` and asks
it — the only suite in this repository that does, and it says out loud which
environment it got, because a lever that silently stopped working would leave a
file of tests that pass by testing `Development` twice. `scripts/smoke.sh` and
the image job in CI ask the same of a running instance, in two HTTP calls.

Four things are still decided by the name, and none of them reaches a running
container:

- **`appsettings.Development.json`** is read under that name only. The image
  does not contain the file: `deploy/Dockerfile.dockerignore` keeps it out of
  the build context and `deploy/Dockerfile` deletes it again after publishing,
  because it carries a local connection string.
- **User secrets** — `UserSecretsId` in `Personalaffe.Api.csproj` — are read
  under that name only, out of the developer's home directory. There is no such
  store in a container.
- **The developer exception page** is put in front of everything under that
  name. It never sees anything: `UseExceptionHandler` sits inside it and answers
  every exception with a problem document, which is what
  `A_bug_is_still_a_bug_and_a_refusal_is_still_a_refusal` holds.
- **The static web assets manifest** is loaded under that name only, which is
  how files a referenced project or package contributes to `wwwroot` are found
  before a publish. Nothing contributes any: the web application is built by its
  own toolchain into `wwwroot` — by `npm run build` locally, by the first stage
  of `deploy/Dockerfile` in the image — and what serves it is the same
  `UseStaticFiles` either way.

And two differences that are not about the name at all, but about where a test
runs. Both are known, and both are covered somewhere the subject is real:

- **The suites reach the instance in-process**, through the test host rather
  than through Kestrel over a socket. What a request line or a header does
  before it reaches routing is Kestrel's, is the same in both, and is nothing
  this product configures — and the image job in CI drives the real container
  over a real port.
- **`pg_dump` and `pg_restore` are in the image and not in the suites.** The
  backup and restore verbs shell out to them, so the integration tests hold
  every refusal and the whole file half without a PostgreSQL client anywhere,
  and `scripts/rehearse-a-restore.sh` runs the real tools against the real image
  nightly and on demand. See [Backing it up](#backing-it-up).

## The Trash empties itself

Deleting a knowledge page, a task, a list, a file or a folder puts it in the
Trash rather than destroying it, and `PERSONALAFFE_TRASH_RETENTION` is how long
it stays there. Thirty days by default. A Scratchpad entry is not covered: it is
temporary by definition and its deletion is immediate.

**The sweep runs inside the instance** — no cron, no second container, nothing
for an operator to install. It happens once at start and once an hour after
that, and the interval is not a variable: what an operator might want to change
is how long things are kept, not how often something looks.

**A week of downtime costs nothing.** The sweep works from the deadline and not
from what it last did, so the first one after an outage removes everything that
expired while nothing was running. It is safe to run twice and safe to interrupt.

**Two containers over one database do the work once.** The sweep takes a
Postgres advisory lock, the same way the migrator does; an instance that finds
somebody else sweeping skips that round rather than queueing to redo it.

Changing the variable moves the deadline and nothing else. Shortening it expires
more on the next sweep; lengthening it never brings back what is already gone.
A value the instance will not accept — not a whole number, or outside the two
bounds — stops the start with one line naming the variable.

What a sweep removed is one line in the log per sweep, at `Information`: counts
per application, and never a name or a word of what the owner wrote.

```
Swept the Trash: removed 4 expired item(s), Knowledge: 3, Files: 1.
```

**Four of the five applications fill the Trash**: Files, Knowledge, Tasks and Bookmarks.
The Scratchpad deliberately never puts anything there — what it deletes is
destroyed. A page goes with its history, a list with its tasks, a folder with
everything in it. When the sweep removes a file, it removes the row and then the
bytes — in that order, so that an instance killed between the two leaves bytes
nobody points at rather than a row whose file is missing. The tidy-up below is
what takes those away.

## The storage volume tidies itself up

Storing a file writes the bytes first and the row second, which is what keeps an
instance killed mid-upload from leaving a row whose file is gone. What it can
leave instead is bytes nothing points at: an upload whose connection went away,
or one that landed a moment before the process died. **A third sweep, in the
same hourly loop, removes them.**

```
Tidied the storage volume: removed 2 file(s) nothing pointed at.
```

It removes two things and nothing else: an unfinished upload under `incoming/`,
and a file under `files/` whose row is gone. **Both only when they have not been
written to for an hour**, which is what keeps an upload still arriving safe —
far longer than any upload this instance accepts.

**What it does not recognise, it leaves alone.** A file under the storage root
whose name is not one this product writes — a restore somebody unpacked by hand,
a note beside the volume — is an operator's own and is never removed. A sweep
that deleted what it did not recognise would eventually delete something that
mattered.

**A file in the Trash keeps its bytes**, and they count towards
`PERSONALAFFE_MAX_STORAGE_MIB`. They are still the owner's to restore; a quota
that ignored them would be one an owner could walk past by deleting and
uploading in turn, and then find they could not restore what they had deleted.
Emptying the Trash is what gives that room back straight away.

## Requests to the weather provider

The weather tile asks
[Open-Meteo](https://open-meteo.com), which needs no account, no API key and no
secret in this file — which is why it is in the MVP at all
([ADR 0009](adr/0009-the-index-is-a-column-and-the-weather-waits-on-nobody.md)).

**What is sent is two coordinates.** The point the owner chose, rounded to four
decimal places, and nothing about who is asking: not the owner's address, not a
session, not the label they gave the place. The label is looked up once, in
Settings, and stored; a tile never asks a geocoder.

**`PERSONALAFFE_WEATHER=off` disables weather requests.** MCP can contact a client’s published identity URL for registration. External-issuer mode also contacts the configured issuer for discovery and signing keys. An instance on a machine that is
supposed to talk to nobody but its owner is a reasonable thing to run, and a
tile is not a reason to take that away. The tile stays on the home page and says
that this instance does not ask.

**A provider that is slow, down or gone is not an incident.** A refused
connection, a 500, a timeout or a body that is not what was expected is "no
reading": the tile says it does not know, the rest of the home page is
untouched, and the line in the log is at information rather than warning —
somebody else's bad afternoon is not this instance's health, and an operator
reading a log during a real outage should not have to rule it out first.

**It cannot hold the home page up.** The weather has an address of its own,
`GET /api/weather`, and is never part of the answer to `GET /api/dashboard`.
Readings are held for `PERSONALAFFE_WEATHER_FRESHNESS`, so a browser left open
troubles the provider four times an hour by default rather than once every
fifteen seconds.

**Attribution is not optional.** What a free provider is paid in is the credit
that travels with every answer; both clients show it beside the number.

## Requests to the language model

The [chat](./chat.md) is the other thing that can talk to somebody outside the
instance, and **it is off unless `PERSONALAFFE_CHAT_TOKEN` is set.** Without it
the chat screen says it is not configured, `GET /api/chat` answers
`"available": false`, and nothing the owner writes leaves the instance.

**With a token, the conversation is what is sent**: the assistant's
instructions, what the owner wrote, what the assistant answered, and what the
workspace tools it called returned — so whatever the assistant reads to answer
goes to the provider too. [`chat.md`](./chat.md) lists it exactly. The default
provider is Hetzner's Inference API, in the EU; `PERSONALAFFE_CHAT_URL` points
it anywhere else that speaks the OpenAI chat completions protocol, including a
model on this machine over plain `http://localhost`.

**The token is a secret like the database password.** It is never logged and
never shown, and the provider's own spending cap (10 € a month by default at
Hetzner) is what bounds what a runaway conversation can cost. A refusal from the
provider is logged at warning with its status and never its body.

**What the assistant may do is an agent access.** Connecting it in the chat
creates one named `Chat assistant`, listed in Settings with every other; its
permissions are changed and it is revoked there. It never deletes anything,
whatever it is granted.

**A turn streams.** The answer is `text/event-stream`, and the instance sends
`X-Accel-Buffering: no` so that nginx passes it on as it is written; Caddy does
so by itself. A proxy that buffers responses makes the chat look frozen until
the whole answer is there, and one with a read timeout under five minutes can
cut off a long one.

## The Scratchpad does not empty itself

**Nothing in the Scratchpad expires.** An entry stays until somebody deletes it
or the owner runs **Cleanup** on the Scratchpad screen. There is no sweep and no
period to configure.

**Cleanup takes what is old and not pinned.** It removes every entry that is not
pinned and has not been changed for 30 days, and the confirmation says how many
that is before anything goes. The age counts from the last change, not from the
capture. A pinned entry stays through every Cleanup. Agent access cannot run one.

**Deletion here is immediate and final.** A Scratchpad entry is not set aside,
does not appear in the Trash, and cannot be restored — by the owner, by an
agent, or by an operator with a shell. The backup is the only way back.

`PERSONALAFFE_SCRATCHPAD_RETENTION` existed until this changed and is now
ignored. An instance that still has it set starts as before; remove it from your
environment when convenient.

## Behind a reverse proxy

The instance terminates no TLS and asks for none: put a proxy you already run in
front of it, give the proxy the certificate, and let it talk to
`127.0.0.1:8080`. **The proxy is yours.** This product does not ship one, does
not configure one, and does not need a particular one — what follows is one
worked configuration so that nothing has to be guessed, and the paragraph after
it is what a different proxy has to be told instead.

Nothing here needs WebSocket, streaming or HTTP/2 to the origin. Every screen
that keeps up with the instance does so by asking again; an upload and a
download are one ordinary request each. A proxy that can pass a large body and
a large response through is the whole requirement.

### Caddy, end to end

```caddyfile
workspace.example.com {
	# The certificate. Caddy gets one from Let's Encrypt on first start and
	# renews it; `tls internal` instead would be its own CA, for a name that
	# is not public.
	tls owner@example.com

	# The instance, on the loopback address the Compose file publishes.
	reverse_proxy 127.0.0.1:8080 {
		# What the instance reads back out, once PERSONALAFFE_TRUSTED_PROXY
		# names this proxy. Caddy sets all three by itself; they are written
		# here because a configuration that relies on a default is one
		# nobody can check.
		header_up X-Forwarded-For {remote_host}
		header_up X-Forwarded-Proto {scheme}
		header_up X-Forwarded-Host {host}
	}

	# No request body limit. The instance has one — PERSONALAFFE_MAX_FILE_MIB,
	# 64 MiB by default — and refuses an over-large upload with a
	# `problem+json` document both clients understand, while the body is still
	# arriving. A smaller limit here would replace that with the proxy's own
	# error page, which neither client can read and which says nothing about
	# what the limit is.

	encode zstd gzip
}
```

`caddy reload --config /etc/caddy/Caddyfile`, and that is the whole of it.

### What another proxy has to be told instead

nginx is the other one most operators already run. Three of its defaults are
wrong for this, and the rest is the same two headers:

```nginx
server {
	listen 443 ssl;
	server_name workspace.example.com;

	ssl_certificate     /etc/letsencrypt/live/workspace.example.com/fullchain.pem;
	ssl_certificate_key /etc/letsencrypt/live/workspace.example.com/privkey.pem;

	location / {
		proxy_pass http://127.0.0.1:8080;

		proxy_http_version 1.1;
		proxy_set_header Host              $host;
		proxy_set_header X-Forwarded-For   $remote_addr;
		proxy_set_header X-Forwarded-Proto $scheme;

		# nginx's default is 1 MiB, and it refuses a larger upload itself
		# with an HTML page the instance never sees and neither client can
		# read. 0 hands every body through and lets the instance answer.
		client_max_body_size 0;

		# And hands it through as it arrives rather than spooling 64 MiB to
		# disk first, so that a refusal arrives while the upload is still
		# going rather than after all of it has been accepted.
		proxy_request_buffering off;

		# A download of a large file is one long response. The default is
		# sixty seconds between reads, which is generous for a volume on the
		# same machine and not for one that is not.
		proxy_read_timeout 300s;
	}
}
```

Apache, HAProxy and Traefik need the same four things and nothing more: the
certificate, the two forwarded headers, a request body limit that is not smaller
than this instance's, and a read timeout that survives a large download.

### Naming the proxy to the instance

`X-Forwarded-For` is a header any client can write, so **nothing is believed
until you name the proxy**. Unset, every request looks as if it came from
whatever spoke to the socket — honest, if unhelpful, and the safe half of the
trade: **the throttle on failed sign-ins is built on that address**, and behind
an unnamed proxy every caller in the world shares one.

Five failures for one account and twenty from one address, both counted over
fifteen minutes, and what a throttled attempt answers is exactly what a wrong
one answers — saying "you are being throttled" would tell a guesser they had
found something worth guessing at.

```sh
PERSONALAFFE_TRUSTED_PROXY=10.0.0.7            # one proxy
PERSONALAFFE_TRUSTED_PROXY=10.0.0.0/24         # a network of them
PERSONALAFFE_TRUSTED_PROXY=all                 # whoever connects
```

`all` belongs behind a proxy that is the only thing able to reach the instance —
which is what publishing the port on loopback does. One hop is believed and two
headers are read, the caller's address and the scheme; a longer chain is not
this product's to reason about.

`PERSONALAFFE_PUBLIC_URL` is the second half of telling the instance where it
is. Browser writes are checked against this origin. Remote MCP also uses it to
construct its public metadata and resource URLs.

## The two volumes, and which commands destroy them

| Volume | What is in it |
| --- | --- |
| `personalaffe-db` | Everything in the database, the file metadata included. |
| `personalaffe-files` | The owner's files, as files, under `files/` — plus `incoming/`, which holds only uploads still arriving. |

They are not the same thing, and **a backup that takes one without the other is
half a backup**: a file is a row in one and bytes in the other, and neither on
its own is the file. A database restored without its volume is a listing of
files that cannot be downloaded; a volume restored without its database is bytes
under names nobody can read. The database maps the owner's filename and stable
file id to the id of the current bytes. Taking them consistently together is
[Backing it up](#backing-it-up), below. `incoming/` is not in a backup: nothing
points at what is in it and the tidy-up empties it within the hour.

```sh
docker compose -f deploy/docker-compose.yml restart      # harmless
docker compose -f deploy/docker-compose.yml up -d        # harmless; recreates containers
docker compose -f deploy/docker-compose.yml down         # harmless; keeps both volumes
docker compose -f deploy/docker-compose.yml down -v      # DESTROYS both volumes
```

The first three are ordinary operations: a container is a process, and
recreating it keeps every byte. **`down -v` is the one that is not.** It removes
the volumes with the containers, and there is no undo — the owner's files and
the whole database go with it. So does `docker volume rm`.

### Volume ownership

The container runs as a non-root user, and the storage volume is created owned
by that user. A volume you mount from the host instead — a bind mount — is owned
by whoever owns the directory on the host, and the instance will refuse to start
if it cannot write there. The log says so, naming the path and the variable;
`chown` the directory to the container's user, or mount somewhere it can write.

## The log

Structured, to the console, and to nothing else: `docker compose logs -f
personalaffe`. personalaffe does not depend on another running affe product to
have a log.

```
[09:42:18 INF] HTTP POST /api/knowledge/pages responded 409 in 5.0712 ms to 203.0.113.9
```

Method, path, status, duration, and who asked — and **nothing the owner or an
agent wrote**. This is a private workspace and its log is not a second copy of
its contents: no title, no file name, no word of a note, and nothing out of a
request body.

**The status is the one the caller was given.** A refusal — a conflict, a stale
write, something not found, something not permitted — is an ordinary line at
information, because it is the product deciding something rather than the
instance failing at something. What is logged at error is a fault nobody
decided, and it is logged once, with its exception; the caller gets a title and
a status and nothing out of it.

**The address is the caller's** once `PERSONALAFFE_TRUSTED_PROXY` names the
proxy, and the proxy's until it does — the same address the throttle on failed
sign-ins counts, so what an operator reads in the log and what the throttle acts
on cannot be two different things.

## Backing it up

```sh
docker compose -f deploy/docker-compose.yml exec -T personalaffe \
  personalaffe backup --to - > personalaffe-$(date -u +%Y%m%d-%H%M%S).tar
```

One command, one file, both stores. Everything else on this page is about
keeping an instance running; this is the part that is about the day it stops.

**Take it somewhere else.** A backup on the machine the instance runs on
survives a mistake and not a disk, and it is the only copy of what the owner has
written. Because it comes out on standard output it can go straight wherever you
already put things — `| ssh`, `| rclone rcat`, `| gpg -e` — with no directory to
create on the container's behalf, no ownership to get right, and nothing that
`docker compose down -v` can take away with the volumes.

### What is in it

| | |
| --- | --- |
| `database.sql` | Everything in the database: the owner and their security material, agent access and its permissions, application switches, tile preferences, the weather place, every page and its revisions, tasks, Scratchpad entries, file metadata — and the Trash, with its deadlines still where they were. |
| `files/…` | All file contents referenced by the database, including files in the Trash, and operator-managed regular files kept under `files/`. |
| `manifest.json` | What this backup is, and it is written **last**. |

The manifest carries the instance's version, the moment it was taken, what took
the dump, the migrations the schema carried, and a length and a SHA-256 for
every part — the dump and each file. That is enough to tell two backups apart,
to check one without the instance it came from, and for a restore to refuse the
wrong one.

**It is last on purpose.** An archive that stops early has no manifest, and an
archive with no manifest is not a backup — which is how an interrupted one is
told from a finished one by something other than its size.

### The pause, and what it costs

The two stores have to be taken as of one moment, so for as long as it runs the
instance is **held still**: reads keep working and writes are refused with
`503 paused`, a sentence saying what is happening, and a `Retry-After` saying
how long. Both clients say something a person understands; `pea` exits 11.

```
This instance is being backed up, and writes are held for the moment so that its
database and its files are taken as of one moment. Try again in a few seconds;
nothing has been changed and nothing has been lost. (paused)
```

`Retry-After` is how long before it is worth asking again — a few seconds — and
not how long the pause may last. The deadline behind the pause is a ceiling
measured in minutes that a backup of a personal workspace goes nowhere near, and
a client told to wait five minutes for half a second of stillness has been given
a worse answer than none.

**How long is "a moment"** is the size of the workspace: the dump, then the
files, at disk speed. On a fresh instance it is under a second; on a few
gigabytes of files it is however long those take to read. It is not a window you
have to schedule around at night — but it is a window, so it is worth knowing
that the owner writing a page during it will be told to press save again.

**Two things cannot happen during it.** A second backup is refused rather than
taking half of a different moment. And the hourly sweep does not run: the backup
takes the lock the sweep takes, so a purge that would have destroyed content
between the dump and the files cannot start, and one that had already started
finishes before the backup begins. Neither is timed and neither is hoped for.

The backup holds a shared lock on the file metadata table from the database
dump through the last archived file. A file change already in flight finishes
before the lock is acquired or waits for it to be released. A missing file
aborts the backup before the manifest is written.

**It ends whether or not anything ends it.** The pause is a deadline in the
database and not a flag in a process: a backup killed between two of its steps
leaves a row saying "still until 10:05", and at 10:05 the instance is writable
again with nobody there to say so. There is no row to find and edit by hand, and
no verb to undo it.

**The container's health check is unaffected**, deliberately: an instance being
backed up is serving, and a Compose that restarted it would interrupt the one
operation that must not be interrupted.

### What it needs, and what it refuses

The dump is taken by `pg_dump`, which is in the image, because the thing that
dumps a PostgreSQL is a PostgreSQL. Its major version is pinned to the one this
Compose file runs. **A database newer than that is refused before anything is
held still**, with the line that says so — the backup does not start, no writes
are refused, and the way through is the database container's own `pg_dump`:

```sh
docker compose -f deploy/docker-compose.yml exec -T db \
  pg_dump -U personalaffe --no-owner --no-privileges personalaffe > database.sql
```

That is half a backup and must be paired with the volume by hand; it is here for
the operator who has upgraded PostgreSQL ahead of this image, not as an
alternative to the verb.

It also refuses, and holds nothing still, when the database does not carry the
schema this build knows — a backup that could not be described is not one worth
taking — and when the storage root is not where
`PERSONALAFFE_STORAGE_ROOT` says.

## Restoring

**A backup that has not been restored is not yet known to be a backup.** Read
this before you need it, and better still, run it once against something you do
not mind losing — `scripts/rehearse-a-restore.sh` does exactly that and is what
CI runs nightly and on demand.

```sh
scripts/restore.sh personalaffe-20260916-143237.tar
```

Three steps and a stop between them, which is why it is a script and not a line:

1. `docker compose stop personalaffe` — the database stays up, because it is
   about to be written to. The instance must not be serving while its own
   database is replaced underneath it.
2. `docker compose run --rm -T personalaffe restore --from -` — a one-off
   container from the same image, with the same volumes and the same connection
   string, reading the archive on its standard input.
3. After a successful restore, `docker compose up -d --wait` starts the instance.

If the restore fails, the script leaves the instance stopped. For a refusal
before installation, you can start it again with its original data. If loading
the database or installing the files failed, keep the instance offline and retry
with a verified backup. The restore output identifies the staging and previous
file directories for inspection. Remove leftover recovery directories after
verifying a successful restore.

### What it refuses, before it changes anything

The archive is
unpacked under the storage root and every part of it is weighed and hashed
against the manifest; only then is the database loaded, in one transaction, and
only then do two renames put the files in place.

| It refuses | Because |
| --- | --- |
| an archive with no `manifest.json` | the manifest is written last, so an archive without one is a backup that was interrupted |
| a file the manifest names and the archive does not carry | half a backup is not a backup, and the failure it would otherwise cause is a download that 404s months later |
| a length or a checksum that does not match | the archive is damaged; better to know now |
| a schema this build does not know | the same refusal an instance makes when it meets a database a newer build wrote — there is no downgrade path |
| a target with migrations absent from the archive | the dump can replace only the database objects it knows. Use fresh volumes and start only the database before restoring. |
| an instance that is not empty | you may have pointed it at the wrong one |

**Nothing is changed by any of those.** The last one is the only one with a way
past it, and it is deliberately a mouthful:

```sh
scripts/restore.sh backup.tar --over-a-populated-instance
```

That replaces the database and the files of an instance that has something in
it. There is no undo.

### What comes back, and the one thing that does not

| | |
| --- | --- |
| The owner's email, password, second factor and unused recovery codes | as they were |
| Every page, its history, every task, every list, every Scratchpad entry | as they were |
| Every file, byte for byte, under the name the database points at | as they were |
| The Trash | as it was, **with its deadlines still counting from the original moments** — something deleted twenty-nine days before the backup has one day left |
| Agent access, its permission per application, and every revocation | as it was |
| Application switches, dashboard tiles, the weather place | as they were |
| **Every signed-in browser** | **signed out** |

**The sessions are the deliberate exception.** A session in a dump is a browser
that was signed in when the backup was taken — possibly months ago, possibly
signed out on purpose since — and bringing one back would undo a decision the
owner made. **Agent access is the opposite case** and survives: it is a
credential the owner issued and has not revoked, and a restore that silently
broke every automation would be a restore nobody could use. A revoked one stays
revoked, because the dump says so.

So: sign in again afterwards, and check something you would notice the loss of.

**The pause in the dump is not your pause.** A backup is taken while the
instance is held still, so the row saying so is in the dump. The restore lets go
of it, and the instance takes writes from the moment it starts.

### Restoring into a newer build

A backup from an older build restores into a newer one and the instance migrates
it on start, exactly as it migrates anything else — **which is how an upgrade by
restore works**, and how the way back from a failed upgrade works. The other
direction is refused: a build does not serve a schema it has never heard of.

## Upgrading

Three commands, and the first one is not optional. Migrations apply themselves
on start, **only ever forward**; there is no downgrade path, so the backup taken
before the upgrade is the way back and there is no other one.

```sh
docker compose -f deploy/docker-compose.yml exec -T personalaffe \
  personalaffe backup --to - > before-the-upgrade.tar   # first, and not pg_dump
docker compose -f deploy/docker-compose.yml pull        # or rebuild
docker compose -f deploy/docker-compose.yml up -d --wait
```

**`personalaffe backup` and not `pg_dump`.** A dump is the database and nothing
else; what an upgrade could cost you is the database *and* the files, and only
the archive carries both with a manifest tying them together ("Backing it up"
above). A `pg_dump` taken before an upgrade is a rollback that comes back with
every file missing.

The archive lands where you ran the command, which is the host and not either
volume — a way back stored inside the thing you are about to change is not one.

**How long it is down.** The instance stops answering when the old container
does and answers again when the new one has migrated and reported ready. On the
rehearsal below, on a laptop, that is **seven seconds**, of which the migration
is a fraction: most of it is a container starting. A migration that rewrites a
large table is longer, and `up -d --wait` is what tells you it is over — without
`--wait` the command returns while the migration is still running.

**What the log says.** Two lines, and they are the whole of it:

```
[17:18:24 INF] Applying 1 migration(s): ["20260916141952_TheMaintenancePause"]
[17:18:24 INF] Schema is current.
```

A build with nothing to do says `Schema is current; nothing to migrate.`
instead, which is also what the second of two containers says: **two starting at
once do not migrate against each other.** The migration takes a Postgres
advisory lock, so the second waits for the first and then finds the work done.
A restart policy that fires during an upgrade is the ordinary way to get two,
and the rehearsal performs the upgrade with a second container beside the first
on purpose.

### When the upgrade is the thing that went wrong

Restore the pre-upgrade backup into a **fresh Compose project** and serve it
with the image that took the backup. A plain SQL dump describes the source
schema. A newer database can contain tables and constraints the dump has
never seen, so it cannot reliably replace that schema in place.

The shipped Compose file gives each project its own database and file volumes.
If you customized it to use external volumes, explicitly named volumes or bind
mounts, give the recovery project fresh storage for **both** services first.
Keep the same public address and port so the reverse proxy reaches the
restored instance. Identify the exact earlier image tag or digest before
stopping the current project.

Run these commands from the same directory and with the same Compose settings
as the upgrade. The database restore command uses the current image. Starting
the application is the step that applies migrations, so select the earlier
image for that step.

```sh
# Substitute the exact image that took before-the-upgrade.tar.
earlier_image='personalaffe:the-one-you-were-on'
rollback_project="personalaffe-rollback-$(date -u +%Y%m%d%H%M%S)"
rollback() { docker compose -p "$rollback_project" -f deploy/docker-compose.yml "$@"; }

docker compose -f deploy/docker-compose.yml stop &&
  rollback up -d --wait db &&
  rollback run --rm -T --no-deps personalaffe restore --from - < before-the-upgrade.tar &&
  PERSONALAFFE_IMAGE="$earlier_image" rollback up -d --wait personalaffe
```

Sign in and check a known page and a file download. The restored workspace
contains the state at backup time. Writes made later are still in the stopped
project's volumes. If the restore fails, keep both projects' volumes and
inspect the output. To return to the upgraded project when it is safe to
serve, stop the recovery project first to release the port.

Record the recovery project name and the earlier image in the installation's
Compose settings before future restarts or updates. In the shipped layout,
`COMPOSE_PROJECT_NAME` and `PERSONALAFFE_IMAGE` in `deploy/.env` select them.

You do not have to roll back to discover the upgrade failed halfway: an instance
started against a schema a newer build wrote **refuses to serve rather than
guessing**, and names what it does not know.

```
[17:18:32 FTL] This database was migrated by a newer personalaffe. It carries 1
migration(s) this version does not know about: 20260916141952_TheMaintenancePause.
Start the version that migrated it, or restore the backup taken before the
upgrade — there is no downgrade path. The instance will not start.
```

So putting the old image back on its own is not a rollback. It is a container
that will not start, which is the honest outcome — the schema in front of it is
one it misunderstands, and serving it would be worse.

### The rehearsal

```sh
scripts/rehearse-an-upgrade.sh
```

The rehearsal builds earlier images from the repository's history and runs
nightly and on demand. It checks a concurrent upgrade, reads the owner's data
through the existing browser session, and verifies that the earlier image
refuses the upgraded schema. It then restores a pre-upgrade backup into a
fresh project and starts the earlier image there. A page written after the
upgrade must be absent from the restored workspace and readable when the
original upgraded project starts again.

Run this script against a disposable installation. It deletes the rehearsal
volumes during setup and cleanup.

## The three verbs this image has

`personalaffe recover-owner`, `personalaffe backup` and `personalaffe restore`,
all three above, and nothing else. They are here for the same reason: **their authorization is that somebody is
standing at the machine**, which is the authorization `pg_dump` has and no token,
permission or header reaches. Migrations apply themselves, so there is no verb
for them; a word this binary does not know stops it with a line saying
where to look, rather than starting a second server on a port that is taken.

## The CLI is not in the image

`pea` is a client of the public API and runs wherever you are: a laptop, a CI
runner, an agent's container. It ships as its own binary — one per platform
under each release, with a checksum beside it
([`docs/install.md`](install.md)) — and needs nothing from this stack but an
address.

```sh
PERSONALAFFE_URL=http://127.0.0.1:8080 pea version
```

The operational verbs `pea` deliberately does not have — migrations, backups —
belong to the binary that has the connection string. An agent's token is not an
authorization to take a copy of everything the owner has ever written, and a
backup that could be started over HTTP would be exactly that.
[`docs/cli.md`](./cli.md) is the rest.
