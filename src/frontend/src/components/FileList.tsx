import { useMemo } from 'react';
import type { EventDetailDto, EventProblemSummaryDto, FileGroupDto } from '../types/archive';
import styles from './FileList.module.css';

export type SortMode = 'name' | 'date';

interface FileListProps {
  event: EventDetailDto;
  sortMode: SortMode;
  onSortChange: (mode: SortMode) => void;
  /** Ordered list of file names after sorting — communicated back to parent for rename */
  onOrderChange: (order: string[]) => void;
  onlyProblems: boolean;
  onOnlyProblemsChange: (onlyProblems: boolean) => void;
  isLoading?: boolean;
  hasError?: boolean;
}

function isProblemFile(file: FileGroupDto): boolean {
  return !file.isValid || file.isOrphaned || file.xmpUnassignedReason !== null || (file.problemReasons?.length ?? 0) > 0;
}

function getSummary(event: EventDetailDto): EventProblemSummaryDto {
  if (event.problemSummary) return event.problemSummary;
  let totalGroups = 0;
  let problemEntryCount = 0;
  let invalidNameCount = 0;
  let orphanedDngCount = 0;
  let unassignedXmpCount = 0;
  for (const file of event.files) {
    if (isProblemFile(file)) problemEntryCount++;
    if (file.xmpUnassignedReason) {
      unassignedXmpCount++;
      if (!file.isValid) invalidNameCount++;
      continue;
    }
    totalGroups++;
    if (!file.isValid) invalidNameCount++;
    if (file.isOrphaned) orphanedDngCount++;
  }
  return { totalGroups, problemEntryCount, invalidNameCount, orphanedDngCount, unassignedXmpCount };
}

function formatSummary(summary: EventProblemSummaryDto, isLoading: boolean, hasError: boolean): string {
  const groupLabel = `${summary.totalGroups} ${summary.totalGroups === 1 ? 'Dateigruppe' : 'Dateigruppen'}`;
  if (isLoading) return `${groupLabel} · Prüfstatus wird geladen…`;
  if (hasError) return `${groupLabel} · Prüfstatus nicht aktuell (Laden fehlgeschlagen)`;
  if (summary.problemEntryCount === 0) return `${groupLabel} · Keine Probleme`;

  const parts = [groupLabel];
  if (summary.invalidNameCount > 0) {
    parts.push(`${summary.invalidNameCount} mit ungültigem Namen`);
  }
  if (summary.orphanedDngCount > 0) {
    parts.push(`${summary.orphanedDngCount} ${summary.orphanedDngCount === 1 ? 'verwaiste DNG' : 'verwaiste DNGs'}`);
  }
  if (summary.unassignedXmpCount > 0) {
    parts.push(`${summary.unassignedXmpCount} nicht zugeordnete XMP`);
  }
  return parts.join(' · ');
}

export function FileList({
  event,
  sortMode,
  onSortChange,
  onOrderChange,
  onlyProblems,
  onOnlyProblemsChange,
  isLoading = false,
  hasError = false,
}: FileListProps) {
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
    // Notify parent of current unfiltered order
    onOrderChange(sorted.filter((f) => !f.xmpUnassignedReason).map((f) => f.name));
    return sorted;
  // onOrderChange is stable (passed from parent) — only re-run when files or sortMode changes
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [event.files, sortMode]);

  const visibleFiles = useMemo(
    () => (onlyProblems ? sortedFiles.filter(isProblemFile) : sortedFiles),
    [sortedFiles, onlyProblems],
  );

  const summary = useMemo(() => getSummary(event), [event]);
  const summaryText = formatSummary(summary, isLoading, hasError);
  const summaryClass = [
    styles.summary,
    !isLoading && !hasError && summary.problemEntryCount === 0 ? styles.summaryOk : '',
    !isLoading && !hasError && summary.problemEntryCount > 0 ? styles.summaryProblem : '',
  ]
    .filter(Boolean)
    .join(' ');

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
          <button
            type="button"
            className={[styles.sortBtn, onlyProblems ? styles.sortActive : ''].filter(Boolean).join(' ')}
            aria-pressed={onlyProblems}
            onClick={() => onOnlyProblemsChange(!onlyProblems)}
            title="Nur Einträge mit Problemen anzeigen"
          >
            Nur Probleme
          </button>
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

      <p className={summaryClass} role="status">
        {summaryText}
      </p>

      {event.files.length === 0 ? (
        <p className={styles.empty}>Keine Dateien vorhanden.</p>
      ) : visibleFiles.length === 0 ? (
        <p className={styles.empty}>
          {isLoading
            ? 'Prüfstatus wird aktualisiert…'
            : hasError
              ? 'Prüfstatus konnte nicht aktualisiert werden.'
              : 'Keine Probleme in dieser Veranstaltung gefunden.'}
        </p>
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
            {visibleFiles.map((file) => (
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
  const reasons = file.problemReasons;
  const hasExplicitReasons = reasons !== undefined && reasons.length > 0;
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
        {hasExplicitReasons ? (
          <div className={styles.reasonList}>
            {reasons.map((problem) => {
              const isWarning = problem.startsWith('Verwaiste DNG') || problem.startsWith('Nicht zugeordnet');
              return (
                <span
                  key={problem}
                  className={isWarning ? styles.statusOrphaned : styles.statusInvalid}
                >
                  {problem}
                </span>
              );
            })}
          </div>
        ) : (
          <>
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
          </>
        )}
      </td>
    </tr>
  );
}
