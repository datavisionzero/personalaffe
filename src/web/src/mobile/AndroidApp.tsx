import { useCallback, useEffect, useState, type FormEvent, type ReactNode } from "react";
import { CheckIcon, CopyIcon, QrCodeIcon, ShieldAlertIcon, SmartphoneIcon } from "lucide-react";
import { Link } from "react-router";

import { api, type Schemas } from "@/api/client";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { AgentPermissions } from "@/agents/AgentPermissions";
import { PairingCode } from "@/mobile/PairingCode";
import { Field, Refused } from "@/shared/Form";
import { refusal } from "@/session/useSession";

type Agent = Schemas["AgentResponse"];
type Granted = Schemas["Permissions"];

/**
 * Every app connection is an agent access whose name starts with this, whichever
 * way it came in: the built-in issuer names the ones it grants
 * `App <client name> (<hex>)` (McpGrantStore), and a pairing below names its
 * own `App <device name>`. That is how this screen tells a phone from an agent
 * without a second kind of credential.
 */
const appPrefix = "App ";

// What the approval screen starts from, so both ways in offer the same thing.
const startingPermissions: Granted = {
  scratchpad: "read", knowledge: "read", tasks: "read", files: "read", bookmarks: "read", long_term_memory: "none",
};

const applicationNames: Record<keyof Granted, string> = {
  scratchpad: "Scratchpad",
  knowledge: "Knowledge",
  tasks: "Tasks",
  files: "Files",
  bookmarks: "Bookmarks",
  long_term_memory: "Long Term Memory",
};

/** How the app gets in here: the workspace's own sign-in, or a pairing code. */
type Way = { kind: "checking" } | { kind: "sign-in"; address: string } | { kind: "pairing" };

/**
 * The Android app: how to connect it to this instance, and the phones that are.
 *
 * Which way the app connects depends on the instance, not on the owner's taste
 * (docs/operations.md, "Connecting the Android app"). Over HTTPS with the
 * built-in issuer the app signs in through the browser; anywhere else it scans
 * a pairing code. The screen asks the instance's own OAuth metadata which one
 * applies rather than making the owner know about issuers.
 *
 * Underneath, a connected phone is an agent access like any other, and Agent
 * access lists it too. Here it is only what a phone needs: connect, see what it
 * reaches, disconnect.
 */
export function AndroidApp() {
  const way = useWayIn();
  const [agents, setAgents] = useState<Agent[]>();
  const [paired, setPaired] = useState<{ name: string; token: string }>();
  const [pairingInstead, setPairingInstead] = useState(false);
  const [refused, setRefused] = useState<string>();

  const read = useCallback(() => {
    let abandoned = false;

    void (async () => {
      const answer = await api.GET("/api/agents");

      if (!abandoned && answer.data) {
        setAgents(answer.data);
      }
    })();

    return () => {
      abandoned = true;
    };
  }, []);

  useEffect(() => read(), [read]);

  async function pair(device: string, permissions: Granted) {
    setRefused(undefined);

    const answer = await api.POST("/api/agents", { body: { name: appPrefix + device, permissions } });

    if (answer.error) {
      setRefused(refusal(answer.error, answer.response.status).message);
      return;
    }

    setPaired({ name: device, token: answer.data.token });
    read();
  }

  async function disconnect(id: string) {
    setRefused(undefined);

    const answer = await api.DELETE("/api/agents/{id}", { params: { path: { id } } });

    if (answer.error) {
      setRefused(refusal(answer.error, answer.response.status).message);
      return;
    }

    read();
  }

  const phones = (agents ?? []).filter((agent) => agent.name.startsWith(appPrefix) && !agent.revoked_at);
  const pairing = way.kind === "pairing" || pairingInstead;

  return (
    <section aria-labelledby="android-app" className="flex flex-col gap-6">
      <div className="flex flex-col gap-2">
        <h2 id="android-app" className="flex items-center gap-2 text-lg font-semibold">
          <SmartphoneIcon aria-hidden className="text-muted-foreground size-5" />
          Android app
        </h2>
        <p className="text-muted-foreground text-sm text-balance">
          Use this workspace on your phone. Each phone you connect reaches only the applications
          you allow it, and you can disconnect it here at any time.
        </p>
      </div>

      <Refused>{refused}</Refused>

      {paired ? (
        <Paired paired={paired} onDone={() => setPaired(undefined)} />
      ) : (
        <div className="border-border flex flex-col gap-5 rounded-lg border p-5">
          <h3 className="font-medium">Connect a phone</h3>

          {way.kind === "checking" && (
            <p role="status" className="text-muted-foreground text-sm">
              Finding out how the app can connect to this instance…
            </p>
          )}

          {way.kind === "sign-in" && <SignInSteps address={way.address} />}

          {way.kind === "pairing" && (
            <p className="text-muted-foreground text-sm text-balance">
              This instance is not reached over HTTPS with its own sign-in, so the app connects
              with a pairing code: a QR code holding this address and a key made for the phone.
            </p>
          )}

          {way.kind === "sign-in" && !pairingInstead && (
            <div className="border-border border-t pt-4">
              <Button type="button" variant="outline" size="sm" onClick={() => setPairingInstead(true)}>
                <QrCodeIcon aria-hidden />
                Pair with a QR code instead
              </Button>
            </div>
          )}

          {pairing && (
            <div className={way.kind === "sign-in" ? "border-border border-t pt-4" : undefined}>
              <PairForm onPair={pair} />
            </div>
          )}
        </div>
      )}

      <div className="flex flex-col gap-3">
        <h3 className="font-medium">Connected phones</h3>

        {agents !== undefined && phones.length === 0 && (
          <p className="text-muted-foreground text-sm">No phone is connected yet.</p>
        )}

        {phones.length > 0 && (
          <ul className="flex flex-col gap-3">
            {phones.map((phone) => (
              <Phone key={phone.id} phone={phone} onDisconnect={() => disconnect(phone.id)} />
            ))}
          </ul>
        )}

        <p className="text-muted-foreground text-xs text-balance">
          To change which applications a phone reaches, open it under{" "}
          <Link className="text-brand underline-offset-4 hover:underline" to="/settings/agents">
            Agent access
          </Link>
          .
        </p>
      </div>
    </section>
  );
}

/**
 * Asks the instance whether it is its own OAuth issuer for the REST API. An
 * instance that is not answers this address with the web application's HTML,
 * or not at all, which is why the type of the answer is checked too.
 */
function useWayIn(): Way {
  const [way, setWay] = useState<Way>({ kind: "checking" });

  useEffect(() => {
    let abandoned = false;

    void (async () => {
      let next: Way = { kind: "pairing" };

      try {
        const response = await fetch(
          new Request(new URL("/.well-known/oauth-authorization-server", location.origin), { cache: "no-store" }),
        );

        if (response.ok && response.headers.get("Content-Type")?.includes("json")) {
          const metadata = (await response.json()) as { issuer?: unknown; scopes_supported?: unknown };

          if (
            typeof metadata.issuer === "string" &&
            Array.isArray(metadata.scopes_supported) &&
            metadata.scopes_supported.includes("personalaffe.api")
          ) {
            next = { kind: "sign-in", address: metadata.issuer };
          }
        }
      } catch {
        // Nothing to say: pairing works wherever the API does.
      }

      if (!abandoned) {
        setWay(next);
      }
    })();

    return () => {
      abandoned = true;
    };
  }, []);

  return way;
}

function SignInSteps({ address }: { address: string }) {
  return (
    <ol className="flex flex-col gap-4 text-sm">
      <Step number={1}>Install the app on your phone and open it.</Step>
      <Step number={2}>
        <span>Enter this address when the app asks for your workspace:</span>
        <Copyable label="Workspace address" value={address} />
      </Step>
      <Step number={3}>
        The app opens this workspace in the browser. Sign in, check that the request comes from the
        app, choose what it may reach, and allow access.
      </Step>
      <Step number={4}>The browser returns to the app, and the phone appears below.</Step>
    </ol>
  );
}

function Step({ number, children }: { number: number; children: ReactNode }) {
  return (
    <li className="flex gap-3">
      <span
        aria-hidden
        className="bg-muted text-foreground flex size-6 shrink-0 items-center justify-center rounded-full text-xs font-medium"
      >
        {number}
      </span>
      <div className="flex min-w-0 flex-1 flex-col gap-2 pt-0.5">{children}</div>
    </li>
  );
}

function PairForm({ onPair }: { onPair: (device: string, permissions: Granted) => Promise<void> }) {
  const [device, setDevice] = useState("");
  const [permissions, setPermissions] = useState<Granted>(startingPermissions);
  const [sending, setSending] = useState(false);

  async function pair(event: FormEvent) {
    event.preventDefault();
    setSending(true);
    await onPair(device.trim(), permissions);
    setSending(false);
  }

  return (
    <form onSubmit={pair} className="flex flex-col gap-4">
      <Field label="Phone name" hint="So that you can tell your phones apart, and disconnect the right one.">
        <Input
          name="device"
          required
          maxLength={90}
          placeholder="Pixel in the kitchen"
          value={device}
          onChange={(event) => setDevice(event.target.value)}
        />
      </Field>

      <fieldset className="flex flex-col gap-3">
        <legend className="mb-2 text-sm font-medium">What the app may reach</legend>
        <AgentPermissions permissions={permissions} onChange={setPermissions} />
      </fieldset>

      <div>
        <Button type="submit" disabled={sending || device.trim() === ""}>
          <QrCodeIcon aria-hidden />
          Show pairing code
        </Button>
      </div>
    </form>
  );
}

/**
 * The pairing code, once. What the instance keeps is a digest of the token, so a
 * phone that missed it is paired again rather than shown it again.
 */
function Paired({ paired, onDone }: { paired: { name: string; token: string }; onDone: () => void }) {
  const address = location.origin;

  return (
    <div className="border-accent flex flex-col gap-5 rounded-lg border p-5" role="status">
      <h3 className="font-medium">Scan this with the app on {paired.name}</h3>

      <div className="flex flex-col items-center gap-5 sm:flex-row sm:items-start">
        <PairingCode url={address} token={paired.token} />

        <div className="flex min-w-0 flex-1 flex-col gap-4 text-sm">
          <ol className="flex flex-col gap-3">
            <Step number={1}>Open the Android app on the phone.</Step>
            <Step number={2}>Choose to pair with a code and point the camera at this one.</Step>
            <Step number={3}>When the app shows your workspace, come back here and finish.</Step>
          </ol>

          <p className="bg-muted/60 text-muted-foreground flex gap-2 rounded-md p-3 text-xs text-balance">
            <ShieldAlertIcon aria-hidden className="mt-0.5 size-4 shrink-0" />
            <span>
              Whoever sees this code can get into your workspace as this phone. It is shown only
              now; if the phone missed it, disconnect it and pair it again.
            </span>
          </p>

          <details className="group">
            <summary className="text-muted-foreground hover:text-foreground cursor-pointer text-xs">
              Can't scan it? Enter it by hand
            </summary>
            <div className="mt-3 flex flex-col gap-3">
              <Copyable label="Workspace address" value={address} />
              <Copyable label="Key" value={paired.token} />
            </div>
          </details>
        </div>
      </div>

      <div>
        <Button type="button" onClick={onDone}>
          <CheckIcon aria-hidden />
          Done
        </Button>
      </div>
    </div>
  );
}

/**
 * A value to type or copy. The copy button is offered only where the browser
 * lets a page write the clipboard, which an instance reached over plain HTTP
 * does not; the value selects with one click either way.
 */
function Copyable({ label, value }: { label: string; value: string }) {
  const [copied, setCopied] = useState(false);
  const canCopy = window.isSecureContext && navigator.clipboard !== undefined;

  async function copy() {
    try {
      await navigator.clipboard.writeText(value);
      setCopied(true);
    } catch {
      setCopied(false);
    }
  }

  return (
    <div className="flex flex-col gap-1">
      <span className="text-muted-foreground text-xs">{label}</span>
      <div className="flex items-stretch gap-2">
        <code className="border-border bg-muted min-w-0 flex-1 rounded-md border px-3 py-2 font-mono text-sm break-all select-all">
          {value}
        </code>
        {canCopy && (
          <Button
            type="button"
            variant="outline"
            size="icon-lg"
            aria-label={copied ? `${label} copied` : `Copy ${label.toLowerCase()}`}
            onClick={() => void copy()}
          >
            {copied ? <CheckIcon aria-hidden /> : <CopyIcon aria-hidden />}
          </Button>
        )}
      </div>
    </div>
  );
}

function Phone({ phone, onDisconnect }: { phone: Agent; onDisconnect: () => Promise<void> }) {
  const reaches = (Object.keys(applicationNames) as (keyof Granted)[])
    .filter((application) => (phone.permissions[application] ?? "none") !== "none")
    .map((application) =>
      `${applicationNames[application]}${phone.permissions[application] === "read" ? " (read only)" : ""}`,
    );

  return (
    <li className="border-border flex flex-wrap items-start justify-between gap-3 rounded-lg border p-4">
      <div className="flex min-w-0 flex-col gap-1">
        <span className="font-medium break-words">{phone.name.slice(appPrefix.length)}</span>
        <span className="text-muted-foreground text-xs">
          {phone.last_used_at
            ? `Last used ${new Date(phone.last_used_at).toLocaleString()}`
            : "Not used yet"}
        </span>
        <span className="text-muted-foreground text-xs">
          {reaches.length > 0 ? `Reaches ${reaches.join(", ")}` : "Reaches nothing yet"}
        </span>
      </div>
      <Button type="button" variant="outline" size="sm" onClick={() => void onDisconnect()}>
        Disconnect
      </Button>
    </li>
  );
}
