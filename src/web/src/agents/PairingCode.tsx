import { encode } from "uqr";

/**
 * The pairing code for an app: this instance's address and a freshly shown
 * agent token, as one QR code a phone can scan.
 *
 * This is the way in for an instance without HTTPS, such as one on the LAN,
 * where the built-in sign-in is not available (docs/operations.md, "Connecting
 * the Android app"). It carries the token in the clear, like the line above it,
 * and is gone with it when the owner confirms.
 *
 * Drawn here from the module matrix rather than inserted as markup, so nothing
 * but rectangles reaches the page.
 */
export function PairingCode({ url, token }: { url: string; token: string }) {
  const payload = JSON.stringify({ url, token });
  const { data, size } = encode(payload, { ecc: "M", border: 2 });
  const modules = data.flatMap((row, y) => row.flatMap((dark, x) => (dark ? [`M${x} ${y}h1v1h-1z`] : [])));

  return (
    <figure className="flex flex-col gap-2">
      <svg
        role="img"
        aria-label={`Pairing code for ${url}`}
        data-payload={payload}
        viewBox={`0 0 ${size} ${size}`}
        shapeRendering="crispEdges"
        className="size-48 rounded-md bg-white"
      >
        <path d={modules.join("")} fill="#000" />
      </svg>
      <figcaption className="text-muted-foreground text-sm text-balance">
        Scan this in the app to connect it to {url} with this token.
      </figcaption>
    </figure>
  );
}
