import { useEffect } from "react";
import { useAppearance } from "./useAppearance";
import { defaultColour, defaultShape, faviconOf, productName, unnamedInstance } from "./theMark";

export function useBrowserTab(signedIn: boolean) {
  const { appearance: { colour, shape, title }, known } = useAppearance();

  useEffect(() => {
    if (!known) return;

    const previousTitle = document.title;
    const icon = document.querySelector<HTMLLinkElement>('link[rel="icon"]');
    const previousIcon = icon?.href;
    document.title = title ?? (signedIn ? productName : unnamedInstance);
    if (icon) {
      const workspaceIcon = colour === defaultColour && shape === defaultShape
        ? icon.dataset.workspaceIcon : undefined;
      icon.href = signedIn ? workspaceIcon ?? faviconOf(colour, shape) : "data:,";
    }

    return () => {
      document.title = previousTitle;
      if (icon && previousIcon !== undefined) icon.href = previousIcon;
    };
  }, [colour, shape, title, known, signedIn]);
}
