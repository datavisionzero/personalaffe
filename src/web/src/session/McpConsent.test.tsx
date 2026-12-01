import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, expect, it, vi } from "vitest";

import { McpConsent } from "./McpConsent";

afterEach(() => {
  vi.unstubAllGlobals();
  history.replaceState(null, "", "/");
});

it("shows the registered callback and sends only the permissions the owner confirms", async () => {
  history.replaceState(null, "", "/connect/mcp#request=sealed");
  const fetch = vi.fn<typeof globalThis.fetch>()
    .mockResolvedValueOnce(Response.json({
      client_name: "MCP client", client_id: "registered-client", redirect_uri: "http://127.0.0.1:1234/callback",
    }))
    .mockResolvedValueOnce(Response.json({ error_description: "Request expired" }, { status: 400 }));
  vi.stubGlobal("fetch", fetch);

  render(<McpConsent onSessionChanged={() => {}} />);
  expect(await screen.findByText("http://127.0.0.1:1234/callback")).toBeInTheDocument();
  expect(fetch).toHaveBeenCalledTimes(1);
  expect(screen.getByLabelText("files")).toHaveValue("read");
  await userEvent.selectOptions(screen.getByLabelText("files"), "read_write");
  await userEvent.selectOptions(screen.getByLabelText("bookmarks"), "none");
  await userEvent.click(screen.getByRole("button", { name: "Allow access" }));

  expect(await screen.findByRole("alert")).toHaveTextContent("Request expired");
  const [url, options] = fetch.mock.calls[1];
  expect(url).toBe("/oauth/consent");
  expect(options).toMatchObject({ method: "POST", headers: { "X-Personalaffe-CSRF": "1" } });
  expect(JSON.parse(String(options?.body))).toEqual({
    request: "sealed", allow: true,
    permissions: { scratchpad: "read", tasks: "read", knowledge: "read", files: "read_write", bookmarks: "none", long_term_memory: "none" },
  });
});
