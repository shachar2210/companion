import { useEffect, useState, useSyncExternalStore, type CSSProperties } from 'react'
import type { HostConnection } from '../connection'
import type { KeyboardController } from '../keyboardController'
import { MORE_PAGES } from '../keyboardUi'
import { clock } from '../nowPlaying'
import { MoreButton } from './Press'

/**
 * Actions › Media with Now Playing (M2.5): what plays on the PC, its artwork and timeline, play, pause and skip, and the PC's
 * own volume. The phone asks the PC about once a second while this page is open (never otherwise). Without a session, or with
 * Now Playing off on the PC, the media keys are still here.
 */
export function NowPlaying({ connection, keyboard, keysDisabled }: { connection: HostConnection; keyboard: KeyboardController; keysDisabled: boolean }) {
  const media = useSyncExternalStore(connection.media.subscribe, connection.media.getSnapshot)
  useEffect(() => connection.media.watch(), [connection])
  const session = media.session
  const playing = session?.status === 'playing'
  const now = useTicker(playing ? 250 : 0)
  const [seeking, setSeeking] = useState<number | null>(null)
  const keys = MORE_PAGES.find((p) => p.id === 'media')?.items ?? []

  if (!media.loaded && media.error === null) {
    return (
      <div className="now-playing" aria-busy="true">
        <div className="np-card np-skeleton" />
      </div>
    )
  }

  const position = seeking ?? connection.media.position(now)
  const duration = session?.durationMs
  const art = media.art
  return (
    <div className="now-playing">
      {session ? (
        <div className="np-card" style={art ? ({ '--np-art': `url("${art}")` } as CSSProperties) : undefined} data-art={art ? true : undefined}>
          <div className="np-top">
            <div className="np-art" aria-hidden="true">
              {art ? <img src={art} alt="" draggable={false} /> : <NoteMark />}
            </div>
            <div className="np-text">
              <p className="np-title">{session.title}</p>
              {session.artist && <p className="np-artist">{session.artist}</p>}
              {session.album && <p className="np-album">{session.album}</p>}
            </div>
          </div>
          {duration !== undefined && duration > 0 && (
            <div className="np-timeline">
              <input
                type="range"
                className="np-seek"
                min={0}
                max={duration}
                step={1000}
                value={Math.min(position, duration)}
                disabled={!session.canSeek}
                aria-label="Position"
                aria-valuetext={`${clock(position)} of ${clock(duration)}`}
                style={{ '--fill': `${(Math.min(position, duration) / duration) * 100}%` } as CSSProperties}
                onChange={(e) => setSeeking(Number(e.target.value))}
                onPointerUp={() => {
                  if (seeking !== null) connection.media.control('seek', seeking)
                  setSeeking(null)
                }}
                onKeyUp={() => {
                  if (seeking !== null) connection.media.control('seek', seeking)
                  setSeeking(null)
                }}
              />
              <div className="np-times" aria-hidden="true">
                <span>{clock(position)}</span>
                <span>-{clock(Math.max(0, duration - position))}</span>
              </div>
            </div>
          )}
          <div className="np-controls">
            <button type="button" className="np-button" aria-label="Previous" disabled={!session.canPrevious} onClick={() => connection.media.control('previous')}>
              <svg viewBox="0 0 24 24" width="30" height="30" aria-hidden="true">
                <path fill="currentColor" d="M6 5a1 1 0 0 1 1 1v4.6l9.4-5.4A1.2 1.2 0 0 1 18.2 6.2v11.6a1.2 1.2 0 0 1-1.8 1L7 13.4V18a1 1 0 1 1-2 0V6a1 1 0 0 1 1-1z" />
              </svg>
            </button>
            <button
              type="button"
              className="np-button np-play"
              aria-label={playing ? 'Pause' : 'Play'}
              disabled={playing ? !session.canPause : !session.canPlay}
              onClick={() => connection.media.control('toggle')}
            >
              {playing ? (
                <svg viewBox="0 0 24 24" width="34" height="34" aria-hidden="true">
                  <rect x="6" y="5" width="4" height="14" rx="1.4" fill="currentColor" />
                  <rect x="14" y="5" width="4" height="14" rx="1.4" fill="currentColor" />
                </svg>
              ) : (
                <svg viewBox="0 0 24 24" width="34" height="34" aria-hidden="true">
                  <path fill="currentColor" d="M8.5 5.3A1.3 1.3 0 0 1 10.4 4.2l9 6.6a1.5 1.5 0 0 1 0 2.4l-9 6.6a1.3 1.3 0 0 1-2-1.1z" />
                </svg>
              )}
            </button>
            <button type="button" className="np-button" aria-label="Next" disabled={!session.canNext} onClick={() => connection.media.control('next')}>
              <svg viewBox="0 0 24 24" width="30" height="30" aria-hidden="true">
                <path fill="currentColor" d="M18 5a1 1 0 0 0-1 1v4.6L7.6 5.2A1.2 1.2 0 0 0 5.8 6.2v11.6a1.2 1.2 0 0 0 1.8 1l9.4-5.4V18a1 1 0 1 0 2 0V6a1 1 0 0 0-1-1z" />
              </svg>
            </button>
          </div>
          <Volume connection={connection} />
        </div>
      ) : (
        <div className="np-card np-idle">
          <div className="np-top">
            <div className="np-art" aria-hidden="true">
              <NoteMark />
            </div>
            <div className="np-text">
              <p className="np-title">{media.error === 'disabled' ? 'Now Playing is off' : 'Nothing is playing'}</p>
              <p className="np-artist">
                {media.error === 'disabled'
                  ? 'Turn it on in Companion › Settings › Now Playing on your PC.'
                  : media.error === 'unavailable'
                    ? 'Windows can’t say right now.'
                    : 'Start music or a video on the PC, or use the keys.'}
              </p>
            </div>
          </div>
          <Volume connection={connection} />
          <div className="np-keys">
            {keys.map((item) => (
              <MoreButton key={item.kind === 'key' ? item.key : item.entry.id} item={item} keyboard={keyboard} disabled={keysDisabled} />
            ))}
          </div>
        </div>
      )}
    </div>
  )
}

/** The PC's own volume: a slider (the PC hears it at most every 100 ms) and a mute button. */
function Volume({ connection }: { connection: HostConnection }) {
  const media = useSyncExternalStore(connection.media.subscribe, connection.media.getSnapshot)
  const volume = media.volume
  if (!volume) return null
  const shown = volume.muted ? 0 : volume.level
  return (
    <div className="np-volume">
      <button type="button" className="np-mute" aria-label={volume.muted ? 'Unmute the PC' : 'Mute the PC'} aria-pressed={volume.muted} onClick={() => connection.media.setMuted(!volume.muted)}>
        <svg viewBox="0 0 24 24" width="22" height="22" aria-hidden="true">
          <path fill="currentColor" d="M4 9h3.2L11.6 5.4A.9.9 0 0 1 13 6.1v11.8a.9.9 0 0 1-1.4.7L7.2 15H4a1 1 0 0 1-1-1v-4a1 1 0 0 1 1-1z" />
          {volume.muted ? (
            <path d="M16.5 9.5l5 5m0-5l-5 5" stroke="currentColor" strokeWidth="2" strokeLinecap="round" />
          ) : (
            <path d="M16 8.8a4.5 4.5 0 0 1 0 6.4M18.6 6.3a8 8 0 0 1 0 11.4" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" />
          )}
        </svg>
      </button>
      <input
        type="range"
        className="np-level"
        min={0}
        max={100}
        step={1}
        value={shown}
        aria-label="PC volume"
        aria-valuetext={volume.muted ? 'Muted' : `${volume.level}%`}
        style={{ '--fill': `${shown}%` } as CSSProperties}
        onChange={(e) => connection.media.setVolume(Number(e.target.value))}
      />
      <span className="np-level-value" aria-hidden="true">
        {volume.muted ? '—' : volume.level}
      </span>
    </div>
  )
}

function NoteMark() {
  return (
    <svg viewBox="0 0 24 24" width="30" height="30">
      <path fill="currentColor" d="M19 3.2v11.3a3 3 0 1 1-2-2.8V7.4L10 9v7.5a3 3 0 1 1-2-2.8V6.6a1 1 0 0 1 .8-1l9-2a1 1 0 0 1 1.2 1z" />
    </svg>
  )
}

/** Now, every `ms` milliseconds while `ms` > 0 (the timeline plays forward between the PC's answers). */
function useTicker(ms: number): number {
  const [now, setNow] = useState(() => Date.now())
  useEffect(() => {
    if (ms <= 0) return
    const timer = setInterval(() => setNow(Date.now()), ms)
    return () => clearInterval(timer)
  }, [ms])
  return now
}
