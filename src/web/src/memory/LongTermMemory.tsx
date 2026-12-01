import { Link, useMatch } from "react-router";
import { api, type Schemas } from "@/api/client";
import { Markdown } from "@/shared/Markdown";
import { useAsk } from "@/shared/ask";
import { Busy, Failed } from "@/shell/States";

type Stats = NonNullable<Schemas["DashboardResponse"]["long_term_memory"]>;

function size(bytes: number) {
  const units = ["B", "KiB", "MiB", "GiB", "TiB"];
  let value = bytes;
  let unit = 0;
  while (value >= 1024 && unit < units.length - 1) {
    value /= 1024;
    unit++;
  }
  return `${value.toLocaleString(undefined, { maximumFractionDigits: 1 })} ${units[unit]}`;
}

export function MemoryUsage({ stats }: { stats: Stats }) {
  return (
    <div className="flex flex-col gap-4">
      <dl className="grid gap-x-6 gap-y-3 text-sm sm:grid-cols-3">
        <div>
          <dt className="text-muted-foreground">Database space</dt>
          <dd className="text-lg font-semibold tabular-nums">{size(stats.allocated_bytes)}</dd>
        </div>
        <div>
          <dt className="text-muted-foreground">Active content</dt>
          <dd>{size(stats.active_content_bytes)} · {stats.active_count} {stats.active_count === 1 ? "entry" : "entries"}</dd>
        </div>
        <div>
          <dt className="text-muted-foreground">In Trash</dt>
          <dd>{size(stats.trash_content_bytes)} · {stats.trash_count} {stats.trash_count === 1 ? "entry" : "entries"}</dd>
        </div>
      </dl>
      {stats.largest.length > 0 && <div>
        <h3 className="text-muted-foreground text-xs font-medium uppercase">Largest entries</h3>
        <ul className="mt-1 divide-y">
          {stats.largest.map(entry => <li key={entry.id}>
            <Link to={`/memory/${entry.id}`} className="hover:bg-accent flex items-center justify-between gap-4 rounded px-1 py-2 text-sm">
              <span className="truncate">{entry.title}</span>
              <span className="text-muted-foreground shrink-0 tabular-nums">{size(entry.content_bytes)}</span>
            </Link>
          </li>)}
        </ul>
      </div>}
    </div>
  );
}

export function LongTermMemory() {
  const match = useMatch("/memory/:id");
  return match?.params.id ? <Entry id={match.params.id} /> : <Overview />;
}

function Overview() {
  const { asked, again } = useAsk("/api/memory/stats", signal => api.GET("/api/memory/stats", { signal }));
  return <main className="page-frame">
    <h1 className="text-xl font-semibold">Long Term Memory</h1>
    {asked.at === "asking" && <Busy title="Reading storage usage…" />}
    {asked.at === "failed" && <Failed why={asked.why} again={again} />}
    {asked.at === "known" && <MemoryUsage stats={asked.value} />}
    <p className="text-muted-foreground text-sm">Ask your agent to save a topic to long term memory or recall an earlier decision.</p>
  </main>;
}

function Entry({ id }: { id: string }) {
  const { asked, again } = useAsk(`/api/memory/${id}`, signal =>
    api.GET("/api/memory/{id}", { params: { path: { id } }, signal }));
  return <main className="page-frame">
    <Link className="text-brand text-sm" to="/memory">Long Term Memory</Link>
    {asked.at === "asking" && <Busy title="Reading entry…" />}
    {asked.at === "failed" && <Failed why={asked.why} again={again} />}
    {asked.at === "known" && <>
      <h1 className="text-xl font-semibold">{asked.value.title}</h1>
      <p className="text-muted-foreground text-sm">{asked.value.key}</p>
      <Markdown>{asked.value.body}</Markdown>
      {asked.value.tags.length > 0 && <p className="text-muted-foreground text-sm">{asked.value.tags.join(" · ")}</p>}
      {asked.value.sources.length > 0 && <section><h2 className="font-medium">Sources</h2>
        <ul className="list-inside list-disc break-words">{asked.value.sources.map(source => <li key={source}>{source}</li>)}</ul>
      </section>}
    </>}
  </main>;
}
