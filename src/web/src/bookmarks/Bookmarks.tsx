import { useDestination } from "@/shell/navigation";
import { useState } from "react";
import { Link, useLocation, useSearchParams } from "react-router";
import { ArrowLeftIcon, ArrowRightIcon, FolderIcon, ListFilterIcon, LockKeyholeIcon, PlusIcon, SearchIcon, StarIcon, TagIcon, XIcon } from "lucide-react";
import { api, describe, guardedBy, versionOf } from "@/api/client";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Dialog, DialogContent, DialogTitle, DialogDescription } from "@/components/ui/dialog";
import { Field, Refused, selectClass } from "@/shared/Form";
import { Busy, Failed } from "@/shell/States";
import { useSettled } from "@/search/useFindings";
import { useBookmarkReading } from "./useBookmarkReading";
import { ReadingNotice } from "./ReadingNotice";
import { TagEditor } from "./TagEditor";
import { BookmarkManagement } from "./BookmarkManagement";
import { BookmarkForm } from "./BookmarkForm";
import { BookmarkLink } from "./BookmarkLink";
import { PrivateSwitch } from "./privacy";
import { useBookmarkPrivacy } from "./useBookmarkPrivacy";
import { domainOf, folderPath, useBookmarkDashboard, useBookmarkFolders, useBookmarkList, type Bookmark } from "./useBookmarks";

export function Bookmarks() {
  const privacy = useBookmarkPrivacy();
  const location = useLocation();
  useDestination("/bookmarks", privacy.enabled ? undefined : "Bookmarks");
  return location.pathname.endsWith("/manage") ? <BookmarkManagement key={privacy.epoch} /> : <Dashboard key={privacy.epoch} />;
}

function Dashboard() {
  const privacy = useBookmarkPrivacy();
  const [params, setParams] = useSearchParams();
  const [adding, setAdding] = useState(false);
  const [filtersOpen, setFiltersOpen] = useState(false);
  const [error, setError] = useState<string>();
  const [working, setWorking] = useState(false);
  const query = params.get("q") ?? "";
  const folder = params.get("folder") ?? "";
  const tags = params.getAll("tag");
  const readLater = params.get("read_later") === "true";
  const favorites = params.get("favorites") === "true";
  const offset = Math.max(0, Number(params.get("offset")) || 0);
  const dashboard = useBookmarkDashboard(adding);
  const folders = useBookmarkFolders(adding);
  const list = useBookmarkList(useSettled(query), folder, favorites, readLater ? "reading" : "rank", offset, adding, tags, readLater);
  const filtered = Boolean(query || folder || tags.length || favorites || readLater);
  const allFolders = folders.asked.at === "known" ? folders.asked.value.items : [];
  const currentFolder = allFolders.find((row) => row.id === folder);
  const folderLabel = currentFolder ? folderPath(currentFolder, allFolders) : folder === "unsorted" ? "Unsorted" : "Selected folder";
  const views = ["Overview", "All", "Favorites", "Reading list"] as const;
  const view = readLater ? "Reading list" : favorites ? "Favorites" : filtered || params.get("view") === "all" ? "All" : "Overview";
  function showView(name: typeof views[number]) {
    if (name === "Overview") {
      void setParams({}, { replace: true });
      return;
    }
    const next = new URLSearchParams(params);
    next.delete("view");
    next.delete("favorites");
    next.delete("read_later");
    next.delete("offset");
    if (name === "All") next.set("view", "all");
    if (name === "Favorites") next.set("favorites", "true");
    if (name === "Reading list") next.set("read_later", "true");
    void setParams(next, { replace: true });
  }
  function setTags(values: string[]) {
    const next = new URLSearchParams(params);
    next.delete("tag");
    next.delete("offset");
    values.forEach((tag) => next.append("tag", tag));
    void setParams(next, { replace: true });
  }
  function filter(key: string, value: string) {
    const next = new URLSearchParams(params);
    if (value) next.set(key, value); else next.delete(key);
    if (key !== "offset") next.delete("offset");
    void setParams(next, { replace: true });
  }
  function refresh() { dashboard.refresh(); list.refresh(); }
  const reading = useBookmarkReading(refresh);
  async function favorite(row: Bookmark, value: boolean, after: string | null = null) {
    setError(undefined); setWorking(true);
    try {
      const answer = await api.PUT("/api/bookmarks/{id}/favorite", {
        params: { path: { id: row.id }, ...guardedBy(versionOf(row.updated_at)) },
        headers: privacy.headers, body: { favorite: value, after },
      });
      if (!answer.data) setError(describe(answer.error, answer.response.status));
      refresh();
    } catch { setError("The instance did not answer. Please try again."); }
    finally { setWorking(false); }
  }
  function section(title: string, rows: Bookmark[], empty: string, reorder = false) {
    return <section className="space-y-3" aria-label={title}>
      <h2 className="text-base font-semibold">{title}</h2>
      {rows.length === 0 ? <p className="text-muted-foreground rounded-xl border border-dashed p-5 text-sm">{empty}</p> :
        <ul className="grid min-w-0 gap-3 sm:grid-cols-2 xl:grid-cols-3">
          {rows.map((row, index) => <li key={row.id} className="group min-w-0 rounded-xl border bg-card p-3"
            draggable={reorder && !working} onDragStart={(event) => event.dataTransfer.setData("text/personalaffe-bookmark", row.id)}
            onDragOver={(event) => { if (reorder) event.preventDefault(); }}
            onDrop={(event) => {
              if (!reorder || working) return;
              event.preventDefault();
              const moved = rows.find((candidate) => candidate.id === event.dataTransfer.getData("text/personalaffe-bookmark"));
              if (moved && moved.id !== row.id) void favorite(moved, true, row.id);
            }}>
            <div className="flex items-start gap-3">
              <span aria-hidden className="bg-accent text-accent-foreground flex size-10 shrink-0 items-center justify-center rounded-lg font-semibold">{domainOf(row.url).slice(0, 1).toUpperCase()}</span>
              <BookmarkLink id={row.id} url={row.url} className="min-w-0 flex-1 rounded-sm py-1 outline-none focus-visible:ring-2 focus-visible:ring-ring">
                <span className="block line-clamp-2 break-words font-medium" title={row.title}>{row.title}</span>
                <span className="text-muted-foreground block truncate text-xs">{domainOf(row.url)}</span>
              </BookmarkLink>
              <Button size="icon-sm" variant="ghost" disabled={working} aria-label={`${row.favorite ? "Unpin" : "Pin"} ${row.title}`}
                onClick={() => void favorite(row, !row.favorite)}><StarIcon className={row.favorite ? "fill-current" : ""} /></Button>
            </div>
            <div className="mt-2 flex min-w-0 flex-wrap items-center gap-2 text-xs text-muted-foreground">
              {(row.tags ?? []).slice(0, 2).map((tag) => <span key={tag} className="max-w-20 truncate rounded bg-secondary px-1">{tag}</span>)}
              {row.private && <LockKeyholeIcon aria-label="Private" className="size-3 shrink-0" />}
              <Button size="sm" variant="ghost" disabled={reading.working} aria-label={row.read_later ? `Mark ${row.title} as read` : `Read ${row.title} later`} onClick={() => void reading.change([row], !row.read_later)}>{row.read_later ? "Mark read" : "Read later"}</Button>
              <Link className="mr-auto rounded-sm underline-offset-4 hover:underline" to={`/bookmarks/manage?selected=${row.id}`}>Edit</Link>
              {reorder && <>
                <Button variant="ghost" size="icon-sm" disabled={working || index === 0} aria-label={`Move ${row.title} earlier`}
                  onClick={() => void favorite(row, true, index > 1 ? rows[index - 2].id : null)}><ArrowLeftIcon /></Button>
                <Button variant="ghost" size="icon-sm" disabled={working || index === rows.length - 1} aria-label={`Move ${row.title} later`}
                  onClick={() => void favorite(row, true, rows[index + 1].id)}><ArrowRightIcon /></Button>
              </>}
            </div>
          </li>)}
        </ul>}
    </section>;
  }
  return <main className="page-frame">
    <header className="flex flex-wrap items-center justify-between gap-3">
      <h1 className="text-2xl font-semibold tracking-tight">Bookmarks</h1>
      <div className="flex flex-wrap gap-2"><PrivateSwitch /><Button nativeButton={false} variant="outline" render={<Link to={`/bookmarks/manage?${params}`} />}>Manage</Button>
        <Button onClick={() => setAdding(true)}><PlusIcon /> Add bookmark</Button></div>
    </header>
    <div className="min-w-0 space-y-3">
      <div className="flex flex-col gap-2 md:flex-row md:items-center">
        <div className="flex min-w-0 flex-1 items-center gap-2">
          <div className="relative min-w-0 flex-1">
            <SearchIcon aria-hidden className="pointer-events-none absolute top-1/2 left-3 size-4 -translate-y-1/2 text-muted-foreground" />
            <Input name="query" type="search" aria-label="Search bookmarks" placeholder="Search bookmarks…" className="h-10 pl-9"
              value={query} onChange={(event) => filter("q", event.target.value)} />
          </div>
          <Button variant="outline" className="h-10" aria-expanded={filtersOpen} aria-controls="bookmark-filters"
            onClick={() => setFiltersOpen(!filtersOpen)}><ListFilterIcon aria-hidden /> Filters</Button>
        </div>
        <div role="group" aria-label="Bookmark view" className="flex w-fit max-w-full flex-wrap items-center gap-0.5 rounded-lg bg-muted p-0.5">
          {views.map((name) =>
            <Button key={name} size="sm" variant="ghost" aria-pressed={name === view}
              className="h-9 text-muted-foreground aria-pressed:bg-background aria-pressed:text-foreground aria-pressed:shadow-sm"
              onClick={() => showView(name)}>{name}</Button>)}
        </div>
      </div>
      <div id="bookmark-filters" hidden={!filtersOpen}>
        {filtersOpen && <div className="grid items-start gap-3 rounded-lg border bg-card p-3 sm:grid-cols-2">
          <Field label="Bookmark folder">
            <select name="folder" className={selectClass} value={folder} onChange={(event) => filter("folder", event.target.value)}>
              <option value="">All folders</option><option value="unsorted">Unsorted</option>
              {allFolders.map((row) => <option key={row.id} value={row.id}>{row.effective_private ? "Private · " : ""}{folderPath(row, allFolders)}</option>)}
            </select>
          </Field>
          <TagEditor label="Filter tags (all selected)" value={tags} onChange={setTags} showSelection={false} />
          {readLater && <label className="flex items-center gap-2 text-sm">
            <input name="favorites" type="checkbox" checked={favorites} onChange={(event) => filter("favorites", event.target.checked ? "true" : "")} />
            Favorites only
          </label>}
        </div>}
      </div>
      {filtered && <div className="flex flex-wrap items-center gap-2">
        {folder && <FilterChip label={folderLabel} kind="folder" onRemove={() => filter("folder", "")} />}
        {tags.map((tag) => <FilterChip key={tag} label={tag} kind="tag" onRemove={() => setTags(tags.filter((item) => item !== tag))} />)}
        {readLater && favorites && <FilterChip label="Favorites only" kind="favorites" onRemove={() => filter("favorites", "")} />}
        <Button size="sm" variant="ghost" onClick={() => void setParams({})}>Reset filters</Button>
      </div>}
    </div>
    <ReadingNotice reading={reading} />
    <Refused>{error}</Refused>
    {(dashboard.unanswered || folders.unanswered || list.unanswered) && <p role="status" className="text-muted-foreground text-sm">The latest refresh failed. Displayed links may have changed.</p>}
    {folders.asked.at === "failed" && <Failed why={folders.asked.why} again={folders.again} />}
    {view !== "Overview" ? <>
      {list.asked.at === "asking" && <Busy title="Finding bookmarks…" />}
      {list.asked.at === "failed" && <Failed why={list.asked.why} again={list.again} />}
      {list.asked.at === "known" && <>{section(view === "All" ? "Bookmarks" : view, list.asked.value.items, "No matching bookmarks. Try another search or folder.")}
        <div className="flex gap-2"><Button variant="outline" disabled={offset === 0} onClick={() => filter("offset", String(Math.max(0, offset - 100)))}>Previous</Button>
          <Button variant="outline" disabled={list.asked.value.next_offset === null} onClick={() => filter("offset", String(offset + 100))}>Next</Button></div></>}
    </> : <>
      {dashboard.asked.at === "asking" && <Busy title="Opening bookmarks…" />}
      {dashboard.asked.at === "failed" && <Failed why={dashboard.asked.why} again={dashboard.again} />}
      {dashboard.asked.at === "known" && <>
        {section("Favorites", dashboard.asked.value.favorites, "Pin a bookmark to keep it here. Drag to reorder, or use the arrow buttons.", true)}
        {dashboard.asked.value.has_more_favorites && <Link className="text-sm underline" to="/bookmarks/manage?favorites=true">See all favorites</Link>}
        {section("Often used", dashboard.asked.value.frequent, "Links you open here appear here, based on the last 30 days. Favorites stay above.")}
        {section(`Read later (${dashboard.asked.value.read_later_count ?? 0})`, dashboard.asked.value.read_later ?? [], "Save links for later. Opening a link keeps it here until you mark it as read.")}
        <Link className="text-sm underline" to="/bookmarks?read_later=true">See full reading list</Link>
        {section("Recently added", dashboard.asked.value.recent, "Add your first bookmark to start your collection.")}
      </>}
    </>}
    <Dialog open={adding} onOpenChange={setAdding}><DialogContent className="max-h-[90dvh] overflow-y-auto sm:max-w-lg">
      <DialogTitle>Add bookmark</DialogTitle><DialogDescription>Save a link without fetching anything from its website.</DialogDescription>
      <BookmarkForm folders={allFolders} defaultFolder={folder !== "unsorted" ? folder : undefined} cancel={() => setAdding(false)} saved={() => { setAdding(false); refresh(); }} />
    </DialogContent></Dialog>
  </main>;
}

function FilterChip({ label, kind, onRemove }: { label: string; kind: "folder" | "tag" | "favorites"; onRemove: () => void }) {
  const Icon = { folder: FolderIcon, tag: TagIcon, favorites: StarIcon }[kind];
  return <Button size="sm" variant="secondary" className="max-w-full rounded-full"
    aria-label={`Remove ${kind} filter: ${label}`} onClick={onRemove}>
    <Icon aria-hidden /><span className="min-w-0 truncate">{label}</span><XIcon aria-hidden />
  </Button>;
}
