import { useEffect, useState, type RefObject } from 'react';
import { cancelVideoOverview, getPhotoOverview, getVideoOverview, startVideoOverview } from '../api/archiveApi';
import type { OverviewSelection, PhotoOverviewRow, VideoOverviewStatus, YearOverview } from '../types/yearOverview';
import { YearOverviewTable } from './YearOverviewTable';
import styles from './YearOverviewPanel.module.css';

type PanelStatus = VideoOverviewStatus | { state: 'photos'; overview: YearOverview<PhotoOverviewRow> };

function createVideoJobId(): string {
  // getRandomValues also works on HTTP installations. Set the UUID v4 version and variant.
  const bytes = crypto.getRandomValues(new Uint8Array(16));
  bytes[6] = (bytes[6] & 0x0f) | 0x40;
  bytes[8] = (bytes[8] & 0x3f) | 0x80;
  const hex = Array.from(bytes, byte => byte.toString(16).padStart(2, '0')).join('');
  return [hex.slice(0, 8), hex.slice(8, 12), hex.slice(12, 16), hex.slice(16, 20), hex.slice(20)].join('-');
}

export function YearOverviewPanel({ selection, cancelRef }: {
  selection: OverviewSelection;
  cancelRef: RefObject<(() => Promise<void>) | null>;
}) {
  const { medium, year } = selection;
  const [status, setStatus] = useState<PanelStatus>({ state: 'scanning' });

  useEffect(() => {
    const request = new AbortController();
    const { signal } = request;
    const jobId = medium === 'Video' ? createVideoJobId() : null;
    let finished = false;
    let cancellation: Promise<void> | undefined;
    let pollTimer: number | undefined;

    function stop() {
      request.abort();
      window.clearTimeout(pollTimer);
      if (!finished && jobId !== null) {
        cancellation = cancelVideoOverview(jobId).catch(() => {
          // The server also expires jobs that no longer receive status requests.
        });
      }
      finished = true;
      return cancellation ?? Promise.resolve();
    }

    function cancel() {
      if (!finished) setStatus({ state: 'cancelled' });
      return stop();
    }

    function failed(error: unknown) {
      if (signal.aborted) return;
      void stop();
      setStatus({
        state: 'failed',
        message: error instanceof Error ? error.message : 'Die Jahresübersicht konnte nicht geladen werden.',
      });
    }

    async function poll(id: string) {
      try {
        const next = await getVideoOverview(id, signal);
        if (signal.aborted) return;
        setStatus(next);
        if (next.state === 'scanning' || next.state === 'probing') {
          pollTimer = window.setTimeout(() => void poll(id), 500);
        } else {
          finished = true;
        }
      } catch (error) {
        failed(error);
      }
    }

    cancelRef.current = cancel;
    window.addEventListener('pagehide', cancel);
    if (jobId !== null) {
      void startVideoOverview(year, jobId, signal).then(({ id }) => {
        if (!signal.aborted) void poll(id);
      }).catch(failed);
    } else {
      void getPhotoOverview(year, signal).then(overview => {
        if (signal.aborted) return;
        finished = true;
        setStatus({ state: 'photos', overview });
      }).catch(failed);
    }

    return () => {
      cancelRef.current = null;
      window.removeEventListener('pagehide', cancel);
      void stop();
    };
  }, [medium, year, cancelRef]);

  const loading = status.state === 'scanning' || status.state === 'probing';
  return (
    <section className={styles.panel} aria-labelledby="year-overview-heading">
      <h2 id="year-overview-heading">Jahresübersicht {medium} {year}</h2>
      {status.state === 'scanning' && <p role="status">Archiv wird durchsucht …</p>}
      {(status.state === 'probing' || status.state === 'completed') && (
        <div>
          <label htmlFor="year-overview-progress">{status.checkedFiles} von {status.totalFiles} Videos geprüft</label>
          <progress id="year-overview-progress" value={status.totalFiles === 0 ? 1 : status.checkedFiles}
            max={status.totalFiles || 1} />
        </div>
      )}
      {loading && <button className={styles.action} onClick={() => void cancelRef.current?.()}>Abbrechen</button>}
      {status.state === 'cancelled' && <p role="status">Auswertung abgebrochen.</p>}
      {status.state === 'failed' && (
        <p role="alert" className={styles.error}>
          {status.detail ? `${status.message}\n${status.detail}` : status.message}
        </p>
      )}
      {(status.state === 'completed' || status.state === 'photos') && (
        <YearOverviewTable medium={medium} overview={status.overview} />
      )}
    </section>
  );
}
