import { FavoriteDestination } from "./FavoriteDestination";
import { SearchIcon, WifiOffIcon } from "lucide-react";
import { lazy, Suspense, useEffect, useState, type ReactElement } from "react";
import { Link, Route, Routes, useNavigate } from "react-router";

import { Button } from "@/components/ui/button";
import { LongTermMemory } from "@/memory/LongTermMemory";
import { Bookmarks } from "@/bookmarks/Bookmarks";
import { Chat } from "@/chat/Chat";
import { BookmarkPrivacyProvider, PrivateSwitch } from "@/bookmarks/privacy";
import { useBookmarkPrivacy } from "@/bookmarks/useBookmarkPrivacy";
import { Home } from "@/home/Home";
import { Files } from "@/files/Files";
import { KnowledgeSaveStatus } from "@/knowledge/KnowledgeDraftProvider";
import { Knowledge } from "@/knowledge/Knowledge";
import { Scratchpad } from "@/scratchpad/Scratchpad";
import { Search } from "@/search/Search";
import type { Me } from "@/session/useSession";
import { Settings } from "@/settings/Settings";
import { Tasks } from "@/tasks/Tasks";
import { Trash } from "@/trash/Trash";
import { AccountMenu } from "./AccountMenu";
import { applications, type Application } from "./applications";
import { AppSwitcher } from "./AppSwitcher";
import { NavigationProvider } from "./NavigationProvider";
import { Busy, Denied, Disabled, Empty } from "./States";
import { Keys, ShortcutsDialog } from "./ShortcutsDialog";
import { is, overlaid, typing } from "./shortcuts";
import { useApplications, type TheApplications } from "./useApplications";

// The palette is the one thing in the frame that nobody has asked for yet when
// the frame is drawn. It arrives when it is first opened.
const Palette = lazy(() => import("./Palette").then((module) => ({ default: module.Palette })));

/**
 * The frame every screen sits in: drawn before any content arrives, and never
 * remounted by navigation.
 *
 * <b>One person's workspace, so the frame stands in the whole of it</b> — there
 * is nothing to scope it to. What it holds is the app switcher, the header, the
 * palette, the overview of the keys, and the routes.
 *
 * The applications are asked for once, here, and handed to everything that
 * needs them. An app switcher, a palette and a route each asking on their own would
 * be three requests and three moments at which they could disagree about what
 * this workspace has.
 */
export function Shell({ me, onSignedOut }: { me: Me; onSignedOut: () => void }) {
  const account = `${me.kind}:${me.email ?? me.name ?? ""}`;
  return (
    <BookmarkPrivacyProvider>
      <NavigationProvider key={account} account={account}>
        <Frame me={me} onSignedOut={onSignedOut} />
      </NavigationProvider>
    </BookmarkPrivacyProvider>
  );
}

function Frame({ me, onSignedOut }: { me: Me; onSignedOut: () => void }) {
  const privacy = useBookmarkPrivacy();
  const navigate = useNavigate();
  const applicationsAsked = useApplications();
  const [paletteOpen, setPaletteOpen] = useState(false);
  const [shortcutsOpen, setShortcutsOpen] = useState(false);

  // The keys the frame itself owns, read from `shortcuts.ts` so that this
  // handler and the overview it feeds cannot come apart. `?` and `h` are bare
  // keys on purpose: ⌘P is the browser's print, and bare keys are the alphabet
  // the screens already use rather than a fight with the browser for a
  // modifier.
  useEffect(() => {
    function onKeyDown(event: globalThis.KeyboardEvent) {
      if (document.documentElement.dataset.sessionLocked === "true") return;
      if (is("global:palette", event)) {
        event.preventDefault();
        // One dialog at a time: the palette arrives over whatever the overview
        // was explaining, not behind it.
        setShortcutsOpen(false);
        setPaletteOpen((open) => !open);
        return;
      }

      // Not while something is being typed, and not while a menu or a dialog
      // has the focus — those close with Escape, as they always did.
      if (typing(event) || overlaid(event)) {
        return;
      }

      if (is("global:shortcuts", event)) {
        event.preventDefault();
        setShortcutsOpen(true);
      } else if (is("global:home", event)) {
        event.preventDefault();
        void navigate("/");
      }
    }

    window.addEventListener("keydown", onKeyDown);
    return () => window.removeEventListener("keydown", onKeyDown);
  }, [navigate]);

  return (
    <>
      <div className="flex min-h-svh min-w-0 flex-col">
        <header className="flex min-h-12 shrink-0 flex-wrap items-center gap-2 border-b px-3">
          <AppSwitcher applications={applicationsAsked} chat={me.kind === "owner"} />
          <div className="flex-1" />
          <FavoriteDestination applications={applicationsAsked} />
          {privacy.enabled && <PrivateSwitch />}

          {/* The one thing the frame says about the connection. A workspace
              that has stopped hearing from its instance is still readable, and
              what is on it is what was true a moment ago rather than now. */}
          {applicationsAsked.unanswered && (
            <span
              role="status"
              className="text-muted-foreground flex items-center gap-1.5 text-xs"
            >
              <WifiOffIcon aria-hidden className="size-3.5" />
              <span className="hidden sm:inline">Not answering</span>
            </span>
          )}

          <Button
            variant="outline"
            size="sm"
            className="text-muted-foreground size-11 border-transparent bg-transparent p-0 sm:h-7 sm:w-auto sm:gap-2 sm:border-border sm:bg-background sm:px-2.5"
            aria-label="Search workspace"
            aria-haspopup="dialog"
            onClick={() => setPaletteOpen(true)}
          >
            <SearchIcon aria-hidden className="size-5 sm:size-3.5" />
            <span className="hidden text-xs sm:inline">Search workspace…</span>
            <Keys id="global:palette" className="hidden sm:inline-flex" />
          </Button>

          <AccountMenu
            me={me}
            onShortcuts={() => setShortcutsOpen(true)}
            onSignOut={onSignedOut}
          />
        </header>

        <KnowledgeSaveStatus />
        <Routes>
          <Route path="/" element={<Home key={privacy.epoch} me={me} applications={applicationsAsked} />} />
          <Route path="/trash" element={<Trash key={privacy.epoch} />} />
          <Route path="/search" element={<Search key={privacy.epoch} />} />
          {/* The owner's chat is not an application: no switch, no permission
              row, and the screen itself says whether this instance has one. */}
          <Route path="/chat/*" element={<Chat me={me} />} />
          <Route
            path="/settings/*"
            element={<Settings me={me} applications={applicationsAsked} />}
          />

          {/* One route per application, and one screen behind all four of them
              until the epics that fill them land. The address is real from
              today, so a link into an application keeps working when there is
              something at the end of it. */}
          {applications.map((application) => (
            <Route
              key={application.name}
              path={`${application.path}/*`}
              element={
                <TheApplication application={application} applications={applicationsAsked} />
              }
            />
          ))}

          {/* A typed or stale address is answered inside the frame rather than
              redirected away: landing somewhere else silently hides the typo,
              and a blank page tells nobody anything. */}
          <Route
            path="*"
            element={
              <Empty title="Nothing at this address.">
                <Link className="text-brand underline-offset-4 hover:underline" to="/">
                  Go home
                </Link>
              </Empty>
            }
          />
        </Routes>
      </div>

      <Suspense fallback={null}>
        <Palette
          key={privacy.epoch}
          open={paletteOpen}
          onOpenChange={setPaletteOpen}
          applications={applicationsAsked}
          chat={me.kind === "owner"}
          onShortcuts={() => setShortcutsOpen(true)}
          onSignOut={onSignedOut}
        />
      </Suspense>
      <ShortcutsDialog open={shortcutsOpen} onOpenChange={setShortcutsOpen} />
    </>
  );
}

/**
 * The screen each application has.
 *
 * <b>A full `Record` and not a `Partial` one</b>: every application in
 * `applications.ts` has a screen since PERSONAL-E8, and the type is what keeps
 * that true. A fifth application added without one stops compiling here, which
 * is a better answer than the empty state this used to fall back to.
 */
const screens: Record<Application["name"], () => ReactElement> = {
  long_term_memory: () => <LongTermMemory />,
  bookmarks: () => <Bookmarks />,
  scratchpad: () => <Scratchpad />,
  files: () => <Files />,
  knowledge: () => <Knowledge />,
  tasks: () => <Tasks />,
};

/**
 * What is at an application's address.
 *
 * <b>The two answers a direct link has to be able to give before the screen
 * itself</b>, and they are different answers: this credential may not reach it,
 * or the owner has switched it off. Sending either home would be the same
 * screen for a permission problem and a setting.
 *
 * The first two are settled here, from the answer the frame already has, so
 * that a screen an agent cannot read is never asked for. A screen still answers
 * them for itself: the switch can be thrown while somebody is looking at it.
 */
function TheApplication({
  application,
  applications: asked,
}: {
  application: Application;
  applications: TheApplications;
}) {
  if (asked.asked.at === "asking") {
    return <Busy title={`Opening ${application.label}…`} />;
  }

  const state = asked.stateOf(application.name);

  if (state === undefined || state.permission === "none") {
    return <Denied what={application.label} />;
  }

  if (!state.enabled) {
    return <Disabled what={application.label} />;
  }

  return screens[application.name]();
}
