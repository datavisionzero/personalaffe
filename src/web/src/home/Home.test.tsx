import { screen, within } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";

import {
  anInstance,
  renderWorkspaceAt as renderAt,
  theApplications,
  theDashboard,
  theOwner,
  theWeather,
} from "@/shared/anInstance";
import { Shell } from "@/shell/Shell";

const aTask = {
  id: "0199f0c7-0000-7000-8000-000000000001",
  title: "Milch holen",
  list_id: "0199f0c6-0000-7000-8000-000000000001",
  list: "Einkauf",
  due_on: "2020-01-01",
  updated_at: "2026-09-14T08:30:00.000000Z",
};

const aPage = {
  id: "0199f0c4-0000-7000-8000-000000000001",
  title: "Architecture decisions",
  parent_id: null,
  updated_at: "2026-09-14T08:30:00.000000Z",
};

function home(dashboard = theDashboard(), weather = theWeather()) {
  return anInstance({
    "GET /api/applications": theApplications(),
    "GET /api/dashboard": dashboard,
    "GET /api/weather": weather,
  });
}

describe("the home page", () => {
  afterEach(() => vi.unstubAllGlobals());

  it("draws a tile for every section the instance sent", async () => {
    home(theDashboard({ tasks: [aTask], knowledge: [aPage] }));

    renderAt("/", <Shell me={theOwner} onSignedOut={() => undefined} />);

    const tasks = await screen.findByRole("region", { name: "Tasks" });

    expect(within(tasks).getByRole("link", { name: /Milch holen/ })).toHaveAttribute(
      "href",
      `/tasks/${aTask.list_id}?task=${aTask.id}`,
    );

    // The list is beside the task, because a task on the home page is out of
    // its list.
    expect(within(tasks).getByText("Einkauf")).toBeInTheDocument();

    const knowledge = await screen.findByRole("region", { name: "Knowledge" });
    expect(within(knowledge).getByRole("link", { name: /Architecture decisions/ })).toHaveAttribute(
      "href",
      `/knowledge/${aPage.id}`,
    );
  });

  it("shows database and text usage separately and links to the largest entries", async () => {
    home(theDashboard({ long_term_memory: {
      allocated_bytes: 32768, active_content_bytes: 2000, active_count: 3,
      trash_content_bytes: 80, trash_count: 2,
      largest: [{ id: aPage.id, title: "Backup policy", content_bytes: 1024 }],
    } }));
    renderAt("/", <Shell me={theOwner} onSignedOut={() => undefined} />);
    const memory = within(await screen.findByRole("region", { name: "Long Term Memory" }));
    expect(memory.getByText("32 KiB")).toBeInTheDocument();
    expect(memory.getByText(/3 entries/)).toBeInTheDocument();
    expect(memory.getByText("80 B · 2 entries")).toBeInTheDocument();
    expect(memory.getByRole("link", { name: /Backup policy/ })).toHaveAttribute("href", `/memory/${aPage.id}`);
  });

  it("tells a drawn tile that is empty from a tile that is not drawn", async () => {
    // `[]` against `null` — the instance's two different answers, and the two a
    // person has to be able to tell apart: "there is nothing in it" against "I
    // hid that".
    home(theDashboard({ tiles: { knowledge: { shown: false } }, knowledge: null }));

    renderAt("/", <Shell me={theOwner} onSignedOut={() => undefined} />);

    const tasks = await screen.findByRole("region", { name: "Tasks" });
    expect(within(tasks).getByText("Nothing is open.")).toBeInTheDocument();

    expect(screen.queryByRole("region", { name: "Knowledge" })).toBeNull();
  });

  it("says so when every tile is hidden", async () => {
    home(
      theDashboard({
        tiles: {
          tasks: { shown: false },
          knowledge: { shown: false },
          scratchpad: { shown: false },
          files: { shown: false },
          weather: { shown: false },
        },
        tasks: null,
        knowledge: null,
        scratchpad: null,
        files: null,
      }),
    );

    renderAt("/", <Shell me={theOwner} onSignedOut={() => undefined} />);

    expect(await screen.findByText("Nothing is on this home page.")).toBeInTheDocument();
  });

  it("separates overdue and due-today tasks from later and undated tasks", async () => {
    vi.useFakeTimers({ toFake: ["Date"] });
    try {
      vi.setSystemTime(new Date(2026, 11, 1, 12));
      home(theDashboard({ tasks: [
        { ...aTask, due_on: "2026-11-29" },
        { ...aTask, id: "today", title: "Pay invoice", due_on: "2026-12-01" },
        { ...aTask, id: "later", title: "Collect order", due_on: "2026-12-04" },
        { ...aTask, id: "undated", title: "Sort photos", due_on: null },
      ] }));
      renderAt("/", <Shell me={theOwner} onSignedOut={() => undefined} />);

      const tasks = await screen.findByRole("region", { name: "Tasks" });
      const [due, next] = within(tasks).getAllByRole("list");
      expect(within(due).getByText("2 days overdue")).toHaveAttribute("datetime", "2026-11-29");
      expect(within(due).getByText("Today")).toHaveAttribute("datetime", "2026-12-01");
      expect(within(next).getByRole("link", { name: /Collect order/ }).querySelector("time")).toHaveAttribute("datetime", "2026-12-04");
      expect(within(next).getByRole("link", { name: /Sort photos/ })).toBeVisible();
    } finally {
      vi.useRealTimers();
    }
  });

  it("asks for the weather separately, so the tiles never wait on it", async () => {
    const instance = home(theDashboard({ tasks: [aTask] }));

    renderAt("/", <Shell me={theOwner} onSignedOut={() => undefined} />);

    await screen.findByRole("region", { name: "Tasks" });
    expect(await screen.findByText("Overcast")).toBeInTheDocument();

    // Two documents, two requests. One request for both would be a home page
    // that cannot finish drawing until a provider somewhere else has answered.
    expect(instance.asked.filter((one) => one.path === "/api/dashboard")).toHaveLength(1);
    expect(instance.asked.filter((one) => one.path === "/api/weather")).toHaveLength(1);
  });

  it("credits whoever said what the weather is", async () => {
    home();

    renderAt("/", <Shell me={theOwner} onSignedOut={() => undefined} />);

    expect(await screen.findByText(/Weather data by a test/)).toBeInTheDocument();
  });

  it("says what is true when there is nowhere to look at", async () => {
    home(theDashboard(), theWeather({ place: null, latitude: null, longitude: null, reading: null }));

    renderAt("/", <Shell me={theOwner} onSignedOut={() => undefined} />);

    expect(await screen.findByText(/Nowhere is set/)).toBeInTheDocument();
  });

  it("does not treat a provider that said nothing as a failure", async () => {
    home(theDashboard(), theWeather({ reading: null }));

    renderAt("/", <Shell me={theOwner} onSignedOut={() => undefined} />);

    expect(await screen.findByText(/The provider did not answer/)).toBeInTheDocument();

    // Not an alert, and nothing else on the page is affected.
    expect(screen.queryByRole("alert")).toBeNull();
    expect(await screen.findByRole("region", { name: "Tasks" })).toBeInTheDocument();
  });
});
