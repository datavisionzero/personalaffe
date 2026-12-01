import { useState } from "react";
import { Link } from "react-router";
import {
  ArrowUpIcon, ArrowDownIcon, ChevronDownIcon, HistoryIcon, LayoutGridIcon, StarIcon, XIcon,
} from "lucide-react";
import { Button } from "@/components/ui/button";
import { applicationAt } from "@/shell/applications";
import { useNavigation, type Destination } from "@/shell/navigation";
import type { TheApplications } from "@/shell/useApplications";

export function ContinueWorking({ applications }: { applications: TheApplications }) {
  const navigation = useNavigation();
  const [editing, setEditing] = useState(false);
  const [expanded, setExpanded] = useState(false);
  if (!navigation) return null;

  const offered = (item: Destination) => applications.offered.some(app => app.name === applicationAt(item.path)?.name);
  const favorites = navigation.favorites.filter(offered);
  const shownFavorites = expanded || editing ? favorites : favorites.slice(0, 3);
  const [last, ...earlier] = navigation.recent.filter(offered).slice(0, 6);

  function moveFavorite(index: number, delta: number) {
    if (!navigation) return;
    const from = navigation.favorites.indexOf(favorites[index]);
    const to = navigation.favorites.indexOf(favorites[index + delta]);
    navigation.move(favorites[index].path, to - from);
  }

  return (
    <section aria-labelledby="home-continue" className="bg-card min-w-0 rounded-lg border p-4">
      <h2 id="home-continue" className="mb-3 flex items-center gap-2 text-lg font-semibold">
        <HistoryIcon aria-hidden className="text-brand size-5" />
        Continue working
      </h2>
      {last && (
        <div>
          <div className="mb-1 flex items-center justify-between gap-2">
            <h3 className="text-muted-foreground text-xs font-medium">Last visited</h3>
            <Button variant="ghost" size="sm" onClick={navigation.clearRecent}>Clear history</Button>
          </div>
          <DestinationLink item={last} />
          {earlier.length > 0 && (
            <details className="mt-1">
              <summary className="text-muted-foreground cursor-pointer py-2 text-sm">Earlier visits ({earlier.length})</summary>
              <ul>{earlier.map(item => <li key={item.path}><DestinationLink item={item} /></li>)}</ul>
            </details>
          )}
        </div>
      )}
      {favorites.length > 0 && (
        <section aria-labelledby="home-favorites" className={last ? "mt-3 border-t pt-2" : undefined}>
          <div className="mb-1 flex items-center justify-between gap-2">
            <h3 id="home-favorites" className="text-muted-foreground text-xs font-medium">Favorites</h3>
            <Button variant="ghost" size="sm" aria-pressed={editing} onClick={() => setEditing(!editing)}>
              {editing ? "Done" : "Arrange favorites"}
            </Button>
          </div>
          <ul className="space-y-1">
            {shownFavorites.map((item, index) => (
              <li key={item.path} className="flex flex-wrap items-center gap-x-1">
                <DestinationLink item={item} />
                {editing && (
                  <div className="ml-auto flex gap-1">
                    <Button variant="ghost" className="min-h-11 min-w-11" size="icon-sm"
                      aria-label={`Move ${item.title} earlier`} disabled={index === 0} onClick={() => moveFavorite(index, -1)}>
                      <ArrowUpIcon />
                    </Button>
                    <Button variant="ghost" className="min-h-11 min-w-11" size="icon-sm"
                      aria-label={`Move ${item.title} later`} disabled={index === favorites.length - 1} onClick={() => moveFavorite(index, 1)}>
                      <ArrowDownIcon />
                    </Button>
                    <Button variant="ghost" className="min-h-11 min-w-11" size="icon-sm"
                      aria-label={`Remove ${item.title} from favorites`} onClick={() => navigation.toggle(item)}>
                      <XIcon />
                    </Button>
                  </div>
                )}
              </li>
            ))}
          </ul>
          {favorites.length > 3 && !editing && (
            <Button variant="ghost" size="sm" aria-expanded={expanded} onClick={() => setExpanded(!expanded)}>
              {expanded ? "Show fewer favorites" : `Show all ${favorites.length} favorites`}
            </Button>
          )}
        </section>
      )}
      {!last && favorites.length === 0 && (
        <p className="text-muted-foreground text-sm">
          Open an app below or star a page, list or folder to return to it here.
        </p>
      )}
      {!navigation.saved && <p role="status" className="text-muted-foreground mt-3 text-xs">Browser storage is unavailable. Favorites and recent visits will last for this session.</p>}
    </section>
  );
}

export function AllApps({ applications }: { applications: TheApplications }) {
  const navigation = useNavigation();
  const [open, setOpen] = useState(false);
  if (!navigation || applications.offered.length === 0) return null;

  return (
    <div>
      <Button variant="outline" aria-expanded={open} aria-controls="home-apps" onClick={() => setOpen(!open)}>
        <LayoutGridIcon aria-hidden />
        All apps
        <ChevronDownIcon aria-hidden className={open ? "rotate-180" : undefined} />
      </Button>
      <div id="home-apps" hidden={!open} className="mt-3">
        {navigation.favorites.length >= 40 && <p className="mb-2 text-muted-foreground text-sm">All 40 favorite slots are used. Remove a favorite before adding another.</p>}
        <ul className="grid gap-2 sm:grid-cols-2 lg:grid-cols-3">
          {applications.offered.map(app => {
            const favorite = navigation.favorites.some(item => item.path === app.path);
            return (
              <li key={app.name} className="flex min-w-0 items-center rounded-lg border p-1">
                <Link to={navigation.target(app.path)} className="hover:bg-accent flex min-h-11 min-w-0 flex-1 items-center gap-3 rounded-md px-2 text-sm">
                  <app.icon aria-hidden className="size-5 shrink-0" />
                  <span className="truncate">{app.label}</span>
                </Link>
                <Button variant="ghost" size="icon-sm" className="min-h-11 min-w-11"
                  aria-label={`Favorite ${app.label}`} aria-pressed={favorite}
                  disabled={navigation.favorites.length >= 40 && !favorite}
                  onClick={() => navigation.toggle({ path: app.path, title: app.label })}>
                  <StarIcon className={favorite ? "fill-current" : undefined} />
                </Button>
              </li>
            );
          })}
        </ul>
        <p className="text-muted-foreground mt-3 text-xs">
          Favorites and recent visits are saved in this browser. Private bookmark destinations are never saved.
        </p>
      </div>
    </div>
  );
}

function DestinationLink({ item }: { item: Destination }) {
  const app = applicationAt(item.path)!;
  return (
    <Link to={item.path} className="hover:bg-accent flex min-h-11 min-w-0 flex-1 items-center gap-3 rounded-md px-2 py-1 text-sm">
      <app.icon aria-hidden className="text-muted-foreground size-4 shrink-0" />
      <span className="min-w-0">
        <span className="block truncate">{item.title}</span>
        {item.path !== app.path && <span className="text-muted-foreground block text-xs">{app.label}</span>}
      </span>
    </Link>
  );
}
