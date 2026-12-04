import { screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, describe, expect, it, vi } from "vitest";

import { App } from "@/shell/App";
import { anInstance, refused, renderAt, theAppearance, theApplications, theOwner } from "@/shared/anInstance";

describe("instance identity at sign-in", () => {
  afterEach(() => vi.unstubAllGlobals());

  it.each([null, "Haus und Hof"])("shows the configured title or fallback before login (%s)", async title => {
    const { asked } = anInstance({
      "GET /api/appearance": theAppearance({ title, colour: "teal", shape: "circle" }),
      "GET /api/setup": { body: { required: false } },
      "GET /api/me": refused("unauthenticated", 401),
    });

    renderAt("/", <App />);
    await screen.findByRole("heading", { name: "Sign in" });
    const expected = title ?? "unnamed instance";
    expect(await screen.findByRole("heading", { name: expected, level: 1 })).toBeVisible();
    expect(document.title).toBe(expected);
    expect(screen.queryByTestId("mark")).not.toBeInTheDocument();
    expect(asked.some(request => request.path === "/api/version")).toBe(false);
  });

  it("shows the running version in the signed-in account menu and hides it on sign-out", async () => {
    anInstance({
      "GET /api/setup": { body: { required: false } },
      "GET /api/me": { body: theOwner },
      "GET /api/session/lock": { body: { enabled: false, locked: false, locks_at: null } },
      "GET /api/applications": theApplications(),
      "GET /api/version": { body: { version: "1.4.2" } },
      "DELETE /api/session": {},
    });

    renderAt("/", <App />);
    await userEvent.click(await screen.findByRole("button", { name: `Account: ${theOwner.email}` }));
    expect(await screen.findByText("Version 1.4.2")).toBeVisible();
    await userEvent.click(screen.getByRole("menuitem", { name: "Sign out" }));
    expect(await screen.findByRole("heading", { name: "unnamed instance" })).toBeVisible();
    expect(screen.queryByText(/1\.4\.2/)).not.toBeInTheDocument();
  });
});
