import { act, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, describe, expect, it, vi } from "vitest";
import { anInstance, renderAt } from "@/shared/anInstance";
import { Bookmarks } from "./Bookmarks";
import { BookmarkPrivacyProvider } from "./privacy";

const first = { id: "0199f0c4-0000-7000-8000-000000000001", title: "First link", url: "https://example.com/first", description: "", folder: null, private: false, favorite: true, favorite_position: 1, created_at: "2026-09-20T08:00:00.000000Z", updated_at: "2026-09-20T08:00:00.000000Z" };
const second = { ...first, id: "0199f0c4-0000-7000-8000-000000000002", title: "Second link", favorite_position: 2 };
const dashboard = { favorites: [first, second], frequent: [], recent: [], has_more_favorites: false };
function mount(path = "/bookmarks") { return renderAt(path, <BookmarkPrivacyProvider><Bookmarks /></BookmarkPrivacyProvider>); }
function answers() { return { "GET /api/bookmarks/dashboard": { body: dashboard }, "GET /api/bookmarks/folders": { body: { items: [], next_offset: null } }, "GET /api/bookmarks": { body: { items: [], next_offset: null } } }; }

afterEach(() => vi.unstubAllGlobals());
describe("bookmarks dashboard", () => {
  it("opens the whole paginated collection from the curated overview", async () => {
    const older = { ...first, title: "An older bookmark", favorite: false };
    const instance = anInstance({ ...answers(), "GET /api/bookmarks": { body: { items: [older], next_offset: 100 } } });
    mount();
    const user = userEvent.setup();
    const view = within(screen.getByRole("group", { name: "Bookmark view" }));
    expect(view.getByRole("button", { name: "Overview" })).toHaveAttribute("aria-pressed", "true");
    await screen.findByRole("region", { name: "Often used" });
    expect(screen.queryByRole("link", { name: /An older bookmark/ })).toBeNull();
    await user.click(view.getByRole("button", { name: "All" }));
    expect(view.getByRole("button", { name: "All" })).toHaveAttribute("aria-pressed", "true");
    await screen.findByRole("link", { name: /An older bookmark/ });
    await user.click(screen.getByRole("button", { name: "Next" }));
    await waitFor(() => expect(instance.asked.some((request) =>
      request.path === "/api/bookmarks" && new URLSearchParams(request.query).get("offset") === "100")).toBe(true));
    await user.click(view.getByRole("button", { name: "Overview" }));
    await screen.findByRole("button", { name: "Move Second link earlier" });
  });

  it("keeps combined filters in a saved view and removes chips with the filters closed", async () => {
    const instance = anInstance({ ...answers(), "GET /api/bookmarks/tags": { body: [] } });
    mount("/bookmarks?q=guide&read_later=true&favorites=true&folder=unsorted&tag=work&tag=docs&offset=100");
    const user = userEvent.setup();
    const view = within(screen.getByRole("group", { name: "Bookmark view" }));
    const request = () => new URLSearchParams(instance.asked.filter((row) => row.path === "/api/bookmarks").at(-1)?.query);
    await screen.findByRole("region", { name: "Reading list" });
    expect(view.getByRole("button", { name: "Reading list" })).toHaveAttribute("aria-pressed", "true");
    expect(screen.queryByRole("combobox", { name: "Bookmark folder" })).toBeNull();
    await user.click(screen.getByRole("button", { name: "Remove tag filter: docs" }));
    await waitFor(() => expect(request().getAll("tag")).toEqual(["work"]));
    expect(request().get("offset")).toBe("0");
    expect(request().get("q")).toBe("guide");
    expect(request().get("read_later")).toBe("true");
    expect(request().get("favorites")).toBe("true");
    await user.click(screen.getByRole("button", { name: "Remove folder filter: Unsorted" }));
    await waitFor(() => expect(request().get("unsorted")).toBe("false"));
    await user.click(screen.getByRole("button", { name: "Remove favorites filter: Favorites only" }));
    await waitFor(() => expect(request().get("favorites")).toBe("false"));
    await user.click(view.getByRole("button", { name: "Favorites" }));
    await waitFor(() => expect(request().get("read_later")).toBe("false"));
    expect(request().get("favorites")).toBe("true");
    await user.click(view.getByRole("button", { name: "All" }));
    await waitFor(() => expect(request().get("favorites")).toBe("false"));
    expect(request().getAll("tag")).toEqual(["work"]);
    expect(screen.getByRole("searchbox")).toHaveValue("guide");
    await user.click(screen.getByRole("button", { name: "Reset filters" }));
    await screen.findByRole("region", { name: "Often used" });
  });

  it("keeps folder and tag chips available after closing the filter panel", async () => {
    anInstance({ ...answers(), "GET /api/bookmarks/tags": { body: [] } });
    mount();
    const user = userEvent.setup();
    const filters = screen.getByRole("button", { name: "Filters" });
    await user.click(filters);
    expect(filters).toHaveAttribute("aria-expanded", "true");
    await user.selectOptions(screen.getByRole("combobox", { name: "Bookmark folder" }), "unsorted");
    await user.type(screen.getByLabelText("Filter tags (all selected)"), "Work{Enter}");
    await user.click(filters);
    expect(filters).toHaveAttribute("aria-expanded", "false");
    expect(screen.getByRole("button", { name: "Remove folder filter: Unsorted" })).toBeVisible();
    expect(screen.getByRole("button", { name: "Remove tag filter: work" })).toBeVisible();
  });

  it("opens actual links and reorders favorites using guarded keyboard-accessible buttons", async () => {
    const instance = anInstance({ ...answers(), [`PUT /api/bookmarks/${second.id}/favorite`]: { body: second }, [`POST /api/bookmarks/${first.id}/open`]: { body: {} } });
    mount();
    const user = userEvent.setup();
    const link = await screen.findByRole("link", { name: /First link/ });
    expect(link).toHaveAttribute("href", first.url);
    expect(link).toHaveAttribute("rel", "noopener noreferrer");
    await user.click(link);
    await waitFor(() => expect(instance.asked.some((request) => request.path.endsWith("/open"))).toBe(true));
    await user.click(screen.getByRole("button", { name: "Move Second link earlier" }));
    await waitFor(() => expect(instance.asked.some((request) => request.method === "PUT")).toBe(true));
    const write = instance.asked.find((request) => request.method === "PUT")!;
    expect(write.body).toEqual({ favorite: true, after: null });
    expect(write.headers.get("If-Match")).toContain(second.updated_at);
  });

  it("suggests an editable domain and preserves the form when saving fails", async () => {
    anInstance({ ...answers(), "POST /api/bookmarks": { status: 409, body: { title: "Conflict", status: 409 } } });
    mount(); const user = userEvent.setup();
    await user.click(screen.getByRole("button", { name: "Add bookmark" }));
    const dialog = within(screen.getByRole("dialog"));
    await user.type(dialog.getByLabelText("URL"), "https://docs.example.com/guide");
    await user.tab();
    expect(dialog.getByLabelText("Title")).toHaveValue("docs.example.com");
    await user.click(dialog.getByRole("button", { name: "Add bookmark" }));
    await dialog.findByRole("alert");
    expect(dialog.getByLabelText("URL")).toHaveValue("https://docs.example.com/guide");
  });

  it("discards private results, open forms and late responses on mode changes; remount resets mode", async () => {
    const base = anInstance(answers()).fetch;
    let release: ((response: Response) => void) | undefined;
    let privateCalls = 0;
    vi.stubGlobal("fetch", vi.fn(async (request: Request) => {
      if (new URL(request.url).pathname === "/api/bookmarks/dashboard" && request.headers.get("Personalaffe-Private") === "true") {
        privateCalls++;
        if (privateCalls === 1) return Response.json({ ...dashboard, favorites: [{ ...first, title: "Secret link", private: true }] });
        return new Promise<Response>((resolve) => { release = resolve; });
      }
      return base(request);
    }));
    const view = mount(); const user = userEvent.setup();
    await screen.findByRole("link", { name: /First link/ });
    await user.click(screen.getByRole("button", { name: "Private mode off" }));
    await screen.findByRole("link", { name: /Secret link/ });
    await user.click(screen.getByRole("button", { name: "Add bookmark" }));
    await user.type(screen.getByLabelText("URL"), "https://secret.example.com");
    // Toggle through the provider control; the dialog itself is part of the discarded tree.
    await user.keyboard("{Escape}");
    await user.click(screen.getByRole("button", { name: "Private mode on" }));
    expect(screen.queryByText("Secret link")).not.toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: "Private mode off" }));
    await waitFor(() => expect(release).toBeDefined());
    await user.click(screen.getByRole("button", { name: "Private mode on" }));
    await act(async () => release!(Response.json({ ...dashboard, favorites: [{ ...first, title: "Late secret", private: true }] })));
    expect(screen.queryByText("Late secret")).not.toBeInTheDocument();
    view.unmount(); mount();
    expect(screen.getByRole("button", { name: "Private mode off" })).toHaveAttribute("aria-pressed", "false");
  });
});
