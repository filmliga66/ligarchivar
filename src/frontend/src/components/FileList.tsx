import { useMemo } from 'react';
import type { EventDetailDto, FileGroupDto } from '../types/archive';
import styles from './FileList.module.css';

export type SortMode = 'name' | 'date';

interface FileListProps {
  event: EventDetailDto;
  sortMode: SortMode;
  onSortChange: (mode: SortMode) => void;
  /** Ordered list of file names after sorting — communicated back to parent for rename */
  onOrderChange: (order: string[]) => void;
}

export function FileList({ event, sortMode, onSortChange, onOrderChange }: FileListProps) {
  const sortedFiles = useMemo(() => {
    const sorted = [...event.files].sort((a, b) => {
      if (sortMode === 'date') {
        if (a.lastWriteTimeUtc === null) return b.lastWriteTimeUtc === null ? 0 : 1;
        if (b.lastWriteTimeUtc === null) return -1;
        return (
          new Date(a.lastWriteTimeUtc).getTime() - new Date(b.lastWriteTimeUtc).getTime()
        );
      }
      return a.name.localeCompare(b.name);
    });
    // Notify parent of current order
    onOrderChange(sorted.filter((f) => !f.xmpUnassignedReason).map((f) => f.name));
    return sorted;
  // onOrderChange is stable (passed from parent) — only re-run when files or sortMode changes
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [event.files, sortMode]);

  function formatDate(isoString: string) {
    const d = new Date(isoString);
    return d.toLocaleString('de-DE', {
      day: '2-digit',
      month: '2-digit',
      year: 'numeric',
      hour: '2-digit',
      minute: '2-digit',
      second: '2-digit',
    });
  }

  return (
    <div className={styles.container}>
      <div className={styles.header}>
        <h2 className={styles.eventName}>{event.name}</h2>
        <div className={styles.sortControls}>
          <span className={styles.sortLabel}>Sortierung:</span>
          <button
            className={[styles.sortBtn, sortMode === 'name' ? styles.sortActive : ''].join(' ')}
            onClick={() => onSortChange('name')}
            title="Nach Name sortieren"
          >
            Name
          </button>
          <button
            className={[styles.sortBtn, sortMode === 'date' ? styles.sortActive : ''].join(' ')}
            onClick={() => onSortChange('date')}
            title="Nach Datum sortieren"
          >
            Datum
          </button>
        </div>
      </div>

      {event.files.length === 0 ? (
        <p className={styles.empty}>Keine Dateien vorhanden.</p>
      ) : (
        <table className={styles.table}>
          <thead>
            <tr>
              <th className={styles.th}>Name</th>
              <th className={styles.th}>Erweiterungen</th>
              <th className={styles.th}>Eigenschaften</th>
              <th className={styles.th}>Datum (UTC)</th>
              <th className={styles.th}>Status</th>
            </tr>
          </thead>
          <tbody>
            {sortedFiles.map((file) => (
              <FileRow key={`${file.xmpUnassignedReason ?? 'group'}:${file.name}`} file={file} formatDate={formatDate} />
            ))}
          </tbody>
        </table>
      )}
    </div>
  );
}

interface FileRowProps {
  file: FileGroupDto;
  formatDate: (s: string) => string;
}

function FileRow({ file, formatDate }: FileRowProps) {
  const reason = file.xmpUnassignedReason;
  const rowClass = [
    styles.tr,
    !file.isValid ? styles.invalidRow : '',
    file.isOrphaned || reason ? styles.orphanedRow : '',
  ]
    .filter(Boolean)
    .join(' ');

  return (
    <tr className={rowClass}>
      <td className={styles.td}>
        {file.name}
        {file.sidecars.length > 0 && (
          <details className={styles.sidecars}>
            <summary>{file.sidecars.length} × XMP</summary>
            <ul>
              {file.sidecars.map((sidecar) => (
                <li key={sidecar.name}>
                  {sidecar.name}
                  {!sidecar.isValid && <span className={styles.statusInvalid}> (ungültiger Dateiname)</span>}
                </li>
              ))}
            </ul>
          </details>
        )}
      </td>
      <td className={styles.td}>
        {[...new Set(file.extensions)].map((ext) => (
          <span key={ext} className={styles.tag}>
            {ext}
          </span>
        ))}
      </td>
      <td className={styles.td}>
        {[...new Set(file.properties)].map((prop) => (
          <span key={prop} className={styles.tag}>
            {prop}
          </span>
        ))}
      </td>
      <td className={styles.td}>{file.lastWriteTimeUtc ? formatDate(file.lastWriteTimeUtc) : '—'}</td>
      <td className={styles.td}>
        {reason && (
          <span className={styles.statusOrphaned}>
            Nicht zugeordnet: {reason === 'Ambiguous' ? 'Mehrdeutiger Treffer' : 'Kein passendes Medium'}
          </span>
        )}
        {file.isOrphaned && (
          <span className={styles.statusOrphaned} title="Enthält nur DNG-Dateien; Löschen beim Umbenennen nur nach Bestätigung">
            nur DNG
          </span>
        )}
        {!file.isValid && !file.isOrphaned && !reason && (
          <span className={styles.statusInvalid} title="Ungültiger Dateiname">
            ungültig
          </span>
        )}
        {file.isValid && !file.isOrphaned && !reason && (
          <span className={styles.statusOk}>ok</span>
        )}
      </td>
    </tr>
  );
}
