import { useEffect, useState } from "react";

import { AgentPermissions } from "@/agents/AgentPermissions";
import type { Schemas } from "@/api/client";
import { Button } from "@/components/ui/button";
import { Refused } from "@/shared/Form";

type RequestDetails = {
  client_name: string; client_id: string; redirect_uri: string; resource?: string; kind?: "app" | "mcp";
};

// What the grant reaches, in words the owner recognises. Each kind is its own grant.
const reaches = { app: "The workspace API, for an app", mcp: "The MCP tools, for an AI client" } as const;

export function McpConsent({ onSessionChanged }: { onSessionChanged: () => void }) {
  // Review and submit the same server-issued request even if the URL changes.
  const [ticket] = useState(() => new URLSearchParams(location.hash.slice(1)).get("request") ?? "");
  const [details, setDetails] = useState<RequestDetails>();
  const [permissions, setPermissions] = useState<Schemas["Permissions"]>({
    scratchpad: "read", knowledge: "read", tasks: "read", files: "read", bookmarks: "read", long_term_memory: "none",
  });
  const [error, setError] = useState<string>();
  const [sending, setSending] = useState(false);
  // A native app's own scheme opens the app; if the browser does not follow, the owner can.
  const [returning, setReturning] = useState<string>();

  useEffect(() => {
    const controller = new AbortController();
    async function read() {
      const response = await fetch("/oauth/consent?" + new URLSearchParams({ request: ticket }), {
        credentials: "same-origin", cache: "no-store", signal: controller.signal,
      });
      if (response.status === 401 || response.status === 423) {
        onSessionChanged();
        return;
      }
      const result = await response.json();
      if (!response.ok) throw new Error(result.error_description ?? "The connection request could not be opened.");
      setDetails(result);
    }
    void read().catch((reason: unknown) => {
      if (!controller.signal.aborted) setError(reason instanceof Error ? reason.message : String(reason));
    });
    return () => controller.abort();
  }, [ticket, onSessionChanged]);

  async function decide(allow: boolean) {
    setSending(true);
    setError(undefined);
    try {
      const response = await fetch("/oauth/consent", {
        method: "POST", credentials: "same-origin",
        headers: { "Content-Type": "application/json", "X-Personalaffe-CSRF": "1" },
        body: JSON.stringify({ request: ticket, allow, permissions }),
      });
      if (response.status === 401 || response.status === 423) {
        onSessionChanged();
        return;
      }
      const result = await response.json();
      if (!response.ok) throw new Error(result.error_description ?? result.detail ?? "The connection request could not be completed.");
      if (!/^https?:/i.test(result.redirect_to)) setReturning(result.redirect_to);
      location.replace(result.redirect_to);
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : String(reason));
      setSending(false);
    }
  }

  return (
    <section className="flex flex-col gap-5" aria-labelledby="grant-access">
      <h2 id="grant-access" className="text-xl font-semibold">Grant access to your workspace</h2>
      <Refused>{error}</Refused>
      {!details && !error && <p role="status">Reading the connection request…</p>}
      {details && <>
        <dl className="grid gap-3 text-sm">
          <div><dt className="text-muted-foreground">Client name supplied by the app</dt><dd className="font-medium break-all"><bdi>{details.client_name}</bdi></dd></div>
          <div><dt className="text-muted-foreground">Client ID</dt><dd className="font-mono break-all"><bdi>{details.client_id}</bdi></dd></div>
          <div><dt className="text-muted-foreground">Callback address</dt><dd className="font-mono break-all"><bdi>{details.redirect_uri}</bdi></dd></div>
          {details.kind && <div><dt className="text-muted-foreground">Access to</dt><dd className="font-medium">{reaches[details.kind]}</dd></div>}
        </dl>
        <fieldset disabled={sending} className="flex flex-col gap-3">
          <legend className="mb-2 font-medium">Application permissions</legend>
          <AgentPermissions permissions={permissions} onChange={setPermissions} />
        </fieldset>
        <p className="text-muted-foreground text-sm">
          Allow access only if you started this connection and recognize the callback address.
          You can change or revoke it in Settings → {details.kind === "app" ? "Android app" : "Agent access"}.
        </p>
        <div className="flex gap-2">
          <Button type="button" disabled={sending} onClick={() => void decide(true)}>Allow access</Button>
          <Button type="button" variant="outline" disabled={sending} onClick={() => void decide(false)}>Deny</Button>
        </div>
        {returning && <p role="status" className="text-sm">
          Returning to the app. If it does not open, <a className="underline" href={returning}>continue in the app</a>.
        </p>}
      </>}
    </section>
  );
}
