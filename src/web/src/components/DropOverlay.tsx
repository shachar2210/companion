/**
 * M2.3 (videos M2.4): what dragging photos or videos onto Companion shows (hold a photo in the Photos app, switch to Companion with another
 * finger, let go anywhere). The whole app is the drop area; it never takes the touchpad's touches, since it shows only
 * while something is being dragged over the app.
 */
export function DropOverlay() {
  return (
    <div className="drop-overlay" aria-hidden="true">
      <div className="drop-card">
        <svg viewBox="0 0 24 24" width="34" height="34" aria-hidden="true">
          <path
            fill="currentColor"
            d="M12 2.5a1 1 0 0 1 1 1v9.09l3.3-3.3a1 1 0 1 1 1.4 1.42l-5 5a1 1 0 0 1-1.4 0l-5-5a1 1 0 1 1 1.4-1.42l3.3 3.3V3.5a1 1 0 0 1 1-1zM4 15a1 1 0 0 1 1 1v2.5c0 .28.22.5.5.5h13a.5.5 0 0 0 .5-.5V16a1 1 0 1 1 2 0v2.5a2.5 2.5 0 0 1-2.5 2.5h-13A2.5 2.5 0 0 1 3 18.5V16a1 1 0 0 1 1-1z"
          />
        </svg>
        <strong>Drop to send to your PC</strong>
        <span>Photos and videos are saved on the PC and open there.</span>
      </div>
    </div>
  )
}
