import { usesDns, usesLocalName } from '../environment'

/**
 * The folded "Can't connect?" list (M1.4), on the card when the PC can't be reached and in Settings ›
 * Connection. The browser can't tell a PC that is off from a network or DNS problem, so this lists
 * what to check instead of guessing. It only advises: Companion never changes the iPhone's DNS, the
 * router or the PC's network settings (docs/connection-troubleshooting.md).
 */
export function ConnectionHelp({ open }: { open?: boolean }) {
  const host = typeof location === 'undefined' ? '' : location.hostname
  return (
    <details className="connection-help" open={open}>
      <summary>Can’t connect?</summary>
      <ul>
        <li>The PC is on and awake, and the Companion window is open.</li>
        <li>This iPhone is on the same Wi-Fi as the PC, not mobile data or a guest network.</li>
        <li>The Companion window says whether it allows connections on this network.</li>
        {usesDns(host) && (
          <>
            <li>
              Works on another Wi-Fi but not this one? Its DNS may hide private addresses (“DNS rebinding protection”). Allow <b>{host}</b> in the
              router, or set this Wi-Fi’s DNS on the iPhone to a public resolver such as 1.1.1.1 (Settings › Wi-Fi › ⓘ › Configure DNS).
            </li>
            <li>
              Still nothing with that DNS? The free service behind this name (dynv6) may be having trouble. Wait a few minutes, turn the iPhone’s
              Wi-Fi off and on, and try again.
            </li>
          </>
        )}
        {usesLocalName(host) && (
          <>
            <li>
              The iPhone finds <b>{host}</b> on your Wi-Fi itself. Some guest or mesh networks keep devices from finding each other: use your main
              home Wi-Fi.
            </li>
            <li>
              Did the PC get a new certificate? Install it on this iPhone again and trust it: Companion window on the PC › Settings › Manage
              connection › Install on an iPhone.
            </li>
          </>
        )}
      </ul>
    </details>
  )
}
