import { encode } from "uqr";

/**
 * The pairing code for the Android app: this instance's address and a freshly
 * issued agent token, as one QR code the app scans.
 *
 * This is the way in for an instance without HTTPS, such as one on the LAN,
 * where the built-in sign-in is not available (docs/operations.md, "Connecting
 * the Android app"). It carries the token in the clear and is gone with it when
 * the owner says the phone has it.
 *
 * Drawn here from the module matrix rather than inserted as markup, so nothing
 * but rectangles reaches the page. The white quiet zone stays white in the dark
 * theme too: a camera reads dark modules on a light ground.
 */
export function PairingCode({ url, token }: { url: string; token: string }) {
  const payload = JSON.stringify({ url, token });
  const { data, size } = encode(payload, { ecc: "M", border: 2 });
  const modules = data.flatMap((row, y) => row.flatMap((dark, x) => (dark ? [`M${x} ${y}h1v1h-1z`] : [])));

  return (
    <svg
      role="img"
      aria-label={`Pairing code for ${url}`}
      data-payload={payload}
      viewBox={`0 0 ${size} ${size}`}
      shapeRendering="crispEdges"
      className="size-56 shrink-0 rounded-lg bg-white p-1 shadow-sm ring-1 ring-black/10 sm:size-64"
    >
      <path d={modules.join("")} fill="#000" />
    </svg>
  );
}
