import { screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, describe, expect, it, vi } from "vitest";

import { AndroidApp } from "@/mobile/AndroidApp";
import { anInstance, refused, renderAt } from "@/shared/anInstance";

const reading = {
  scratchpad: "read",
  knowledge: "read",
  tasks: "read",
  files: "read",
  bookmarks: "read",
  long_term_memory: "none",
};

function anAccess(overrides: Record<string, unknown>) {
  return {
    id: "0199a0e0-0000-7000-8000-000000000001",
    name: "App Pixel",
    permissions: reading,
    token_prefix: "pea_AbCdEfGh",
    created_at: "2026-09-13T12:00:00.000000Z",
    token_issued_at: "2026-09-13T12:00:00.000000Z",
    last_used_at: null,
    revoked_at: null,
    ...overrides,
  };
}

const ownIssuer = {
  body: {
    issuer: "https://workspace.example.com",
    scopes_supported: ["personalaffe.mcp", "personalaffe.api"],
  },
};

describe("the Android app", () => {
  afterEach(() => vi.unstubAllGlobals());

  it("tells the app to sign in, with the address to enter, where the instance is its own issuer", async () => {
    anInstance({
      "GET /.well-known/oauth-authorization-server": [ownIssuer],
      "GET /api/agents": [{ body: [] }],
    });

    renderAt("/settings/android", <AndroidApp />);

    expect(await screen.findByText("https://workspace.example.com")).toBeInTheDocument();
    expect(screen.getByText(/Sign in, check that the request comes from the app/)).toBeInTheDocument();
    expect(screen.queryByLabelText("Phone name")).not.toBeInTheDocument();

    await userEvent.click(screen.getByRole("button", { name: "Pair with a QR code instead" }));
    expect(screen.getByLabelText("Phone name")).toBeInTheDocument();
  });

  it("pairs with a code where it is not, and shows the code once", async () => {
    const paired = anAccess({ name: "App Kitchen" });
    const { asked } = anInstance({
      "GET /api/agents": [{ body: [] }, { body: [paired] }],
      "POST /api/agents": [{ status: 201, body: { agent: paired, token: "pea_AbCdEfGhIjKl" } }],
    });

    renderAt("/settings/android", <AndroidApp />);

    expect(await screen.findByText(/connects with a pairing code/)).toBeInTheDocument();
    expect(screen.getByText("No phone is connected yet.")).toBeInTheDocument();

    await userEvent.type(screen.getByLabelText("Phone name"), "Kitchen");
    await userEvent.click(screen.getByRole("button", { name: "Show pairing code" }));

    const shown = await screen.findByRole("status");
    expect(within(shown).getByRole("img", { name: `Pairing code for ${location.origin}` }))
      .toHaveAttribute("data-payload", JSON.stringify({ url: location.origin, token: "pea_AbCdEfGhIjKl" }));
    expect(within(shown).getByText(/shown only now/)).toBeInTheDocument();

    expect(asked.find((request) => request.method === "POST")?.body).toEqual({
      name: "App Kitchen",
      permissions: reading,
    });

    await userEvent.click(within(shown).getByRole("button", { name: "Done" }));
    expect(screen.queryByRole("img", { name: /Pairing code/ })).not.toBeInTheDocument();
    expect(screen.getByText("Kitchen")).toBeInTheDocument();
  });

  it("lists connected phones and nothing else, and disconnects one", async () => {
    const phone = anAccess({ last_used_at: "2026-12-01T08:00:00.000000Z" });
    const agent = anAccess({ id: "0199a0e0-0000-7000-8000-000000000002", name: "the deploy agent" });
    const gone = anAccess({ id: "0199a0e0-0000-7000-8000-000000000003", name: "App Old", revoked_at: "2026-10-01T00:00:00.000000Z" });
    const { asked } = anInstance({
      "GET /api/agents": [{ body: [phone, agent, gone] }, { body: [{ ...phone, revoked_at: "2026-12-11T00:00:00.000000Z" }, agent, gone] }],
      "DELETE /api/agents/0199a0e0-0000-7000-8000-000000000001": [{ body: { ...phone, revoked_at: "2026-12-11T00:00:00.000000Z" } }],
    });

    renderAt("/settings/android", <AndroidApp />);

    const listed = await screen.findByRole("listitem");
    expect(within(listed).getByText("Pixel")).toBeInTheDocument();
    expect(within(listed).getByText(/Reaches Scratchpad \(read only\)/)).toBeInTheDocument();
    expect(screen.queryByText("the deploy agent")).not.toBeInTheDocument();
    expect(screen.queryByText("Old")).not.toBeInTheDocument();

    await userEvent.click(within(listed).getByRole("button", { name: "Disconnect" }));

    expect(await screen.findByText("No phone is connected yet.")).toBeInTheDocument();
    expect(asked.some((request) => request.method === "DELETE")).toBe(true);
  });

  it("says what the instance refused with", async () => {
    anInstance({
      "GET /api/agents": [{ body: [] }],
      "POST /api/agents": [refused("conflict", 409, "Something is already called App Kitchen.")],
    });

    renderAt("/settings/android", <AndroidApp />);

    await userEvent.type(await screen.findByLabelText("Phone name"), "Kitchen");
    await userEvent.click(screen.getByRole("button", { name: "Show pairing code" }));

    expect(await screen.findByRole("alert")).toHaveTextContent("already called App Kitchen");
  });
});
