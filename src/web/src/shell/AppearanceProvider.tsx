import { useEffect } from "react";

import { api } from "@/api/client";
import { useAsk } from "@/shared/ask";
import { productName } from "./theMark";
import { AppearanceContext, theProducts } from "./useAppearance";

/**
 * What this instance is called and what its mark looks like, asked once for the
 * whole application.
 *
 * <b>Nothing waits on it except the name itself.</b> An instance with a title
 * that flashed `personalaffe` for half a second on every load would be worse
 * than one that never had a title — but a sign-in form that waited on what the
 * instance is called would be worse still. So this draws its children at once
 * and hands down `known`, and the two places the name appears hold their space
 * until the instance has said.
 *
 * <b>It is outside the door and it is asked from outside it</b>, which is why
 * this sits above the session rather than inside the workspace: the sign-in
 * screen and the browser tab are exactly where the answer is worth having.
 *
 * A change made on another device arrives here the way it arrives everywhere
 * else — {@link useAsk} asks again on a timer, quietly (PERSONAL-31) — so
 * renaming an instance on a phone renames the tab open on the desk. What is
 * handed down as `again` is the quiet read and not the loud one: the loud one
 * puts the answer back to "asking", and everything in the application is below
 * this.
 */
export function AppearanceProvider({ children }: { children: React.ReactNode }) {
  const { asked, refresh } = useAsk("/api/appearance", (signal) =>
    api.GET("/api/appearance", { signal }),
  );

  const appearance = asked.at === "known" ? asked.value : theProducts;

  // Once it has answered it never goes back to "asking": the address never
  // changes and nothing below calls the loud read, so this settles once and
  // stays settled.
  const settled = asked.at !== "asking";

  useEffect(() => {
    document.documentElement.dataset.markColour = appearance.colour;
    return () => { delete document.documentElement.dataset.markColour; };
  }, [appearance.colour]);

  return (
    <AppearanceContext
      value={{
        appearance,
        name: appearance.title ?? productName,
        known: settled,
        again: refresh,
      }}
    >
      {children}
    </AppearanceContext>
  );
}
