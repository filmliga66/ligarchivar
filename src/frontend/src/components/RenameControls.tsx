import { useEffect, useRef, useState } from 'react';
import { useMutation } from '@tanstack/react-query';
import { renameEvent, renameEventByDateTime, ConflictError, ApiError } from '../api/archiveApi';
import type { EventDetailDto, RenamePreviewDto, RenameRequestDto } from '../types/archive';
import styles from './RenameControls.module.css';

interface RenameControlsProps {
  event: EventDetailDto;
  /** Current display order of file names (from FileList sort state) */
  fileOrder: string[];
  onRenamed: (updated: EventDetailDto) => void;
  onReload: () => void;
  isFilterActive?: boolean;
}

type RenameCommand = { kind: 'sequential'; request: RenameRequestDto } | { kind: 'date' };

export function RenameControls({
  event,
  fileOrder,
  onRenamed,
  onReload,
  isFilterActive = false,
}: RenameControlsProps) {
  const [startNumber, setStartNumber] = useState('1');
  const [error, setError] = useState<string | null>(null);
  const [confirmation, setConfirmation] = useState<{ command: RenameCommand; preview: RenamePreviewDto } | null>(null);
  const dialogRef = useRef<HTMLDialogElement>(null);
  const { path: eventPath, isValid, renameStartRange } = event;

  if (isFilterActive && confirmation !== null) {
    setConfirmation(null);
  }

  const renameMutation = useMutation({
    mutationFn: ({ command, confirmationToken }: { command: RenameCommand; confirmationToken?: string }) =>
      command.kind === 'date'
        ? renameEventByDateTime(eventPath, confirmationToken)
        : renameEvent(eventPath, { ...command.request, confirmationToken }),
    onSuccess: (result, { command }) => {
      if ('filesToDelete' in result) {
        setConfirmation({ command, preview: result });
      } else {
        onRenamed(result);
      }
    },
    onError: (err) => {
      if (err instanceof ConflictError) {
        setError('Umbenennung bereits in Bearbeitung. Bitte warten.');
      } else if (err instanceof ApiError) {
        setError(err.message || `Fehler ${err.status}`);
        if (err.rename && err.rename.renamed + err.rename.deleted > 0) onReload();
      } else if (err instanceof Error) {
        setError('Verbindungsfehler: ' + err.message);
      } else {
        setError('Unbekannter Fehler.');
      }
    },
  });

  useEffect(() => {
    const dialog = dialogRef.current;
    if (confirmation && !isFilterActive && dialog && !dialog.open) dialog.showModal();
    if ((!confirmation || isFilterActive) && dialog?.open) dialog.close();
  }, [confirmation, isFilterActive]);

  function run(command: RenameCommand, confirmationToken?: string) {
    if (isFilterActive) return;
    setConfirmation(null);
    setError(null);
    renameMutation.mutate({ command, confirmationToken });
  }

  const isBusy = renameMutation.isPending;
  const pendingKind = isBusy ? renameMutation.variables.command.kind : null;
  const result = renameMutation.data;
  const summary = result && !('filesToDelete' in result) ? result.rename : undefined;
  const number = Number(startNumber);
  const hasStartRange = renameStartRange !== null && renameStartRange.max >= renameStartRange.min;
  const numberInvalid = hasStartRange && (!Number.isInteger(number)
    || number < renameStartRange.min || number > renameStartRange.max);
  const describedBy = !isValid
    ? 'rename-disabled'
    : isFilterActive
      ? 'rename-filter-disabled'
      : 'rename-start-range';

  return (
    <div className={styles.container}>
      {!isValid && (
        <p id="rename-disabled">Der Veranstaltungsordner hat einen ungültigen Namen. Dateien können hier nicht umbenannt werden.</p>
      )}
      {isFilterActive && (
        <p id="rename-filter-disabled" className={styles.filterNotice} role="status">
          Der Filter „Nur Probleme“ ist aktiv. Umbenennen ist nur bei vollständiger Dateiliste möglich.
        </p>
      )}
      <div className={styles.row}>
        <div className={styles.startNumberGroup}>
          <label htmlFor="startNumber" className={styles.label}>
            Startnummer
          </label>
          <input
            id="startNumber"
            type="number"
            min={hasStartRange ? renameStartRange.min : undefined}
            max={hasStartRange ? renameStartRange.max : undefined}
            className={styles.numberInput}
            value={startNumber}
            onChange={(e) => setStartNumber(e.target.value)}
            disabled={isBusy || !hasStartRange}
            aria-invalid={numberInvalid}
            aria-describedby={describedBy}
          />
        </div>

        <button
          className={[styles.btn, styles.btnPrimary].join(' ')}
          onClick={() => run({ kind: 'sequential', request: {
            startNumber: number,
            fileOrder: fileOrder.length > 0 ? fileOrder : undefined,
          } })}
          disabled={isBusy || !isValid || isFilterActive || !hasStartRange || numberInvalid}
          aria-describedby={describedBy}
          title="Dateien fortlaufend umnummerieren (in aktueller Sortierreihenfolge)"
        >
          {pendingKind === 'sequential' ? 'Umbenennen…' : 'Umbenennen'}
        </button>

        <button
          className={[styles.btn, styles.btnSecondary].join(' ')}
          onClick={() => run({ kind: 'date' })}
          disabled={isBusy || !isValid || isFilterActive}
          aria-describedby={!isValid ? 'rename-disabled' : isFilterActive ? 'rename-filter-disabled' : undefined}
          title="Dateien nach Dateidatum umbenennen"
        >
          {pendingKind === 'date' ? 'Nach Datum…' : 'Nach Datum umbenennen'}
        </button>
      </div>
      {isValid && (
        <p id="rename-start-range" role={numberInvalid ? 'alert' : undefined}>
          {hasStartRange
            ? <>{numberInvalid && 'Bitte eine ganze Startnummer im zulässigen Bereich eingeben. '}
                Zulässige Startnummern für diese Dateiliste: {renameStartRange.min} bis {renameStartRange.max}.</>
            : 'Für diese Dateiliste gibt es keine zulässige Startnummer. Sie umfasst zu viele Dateigruppen.'}
        </p>
      )}

      <dialog
        ref={dialogRef}
        className={styles.dialog}
        aria-labelledby="dng-confirmation-title"
        aria-describedby="dng-confirmation-warning"
        onCancel={() => setConfirmation(null)}
      >
        {confirmation && (
          <>
            <h2 id="dng-confirmation-title">Löschen beim Umbenennen bestätigen</h2>
            <p id="dng-confirmation-warning">Diese DNG-Dateien werden beim Umbenennen endgültig gelöscht:</p>
            <ul>
              {confirmation.preview.filesToDelete.map((name) => <li key={name}>{name}</li>)}
            </ul>
            <div className={styles.row}>
              <button autoFocus className={`${styles.btn} ${styles.btnSecondary}`} onClick={() => setConfirmation(null)}>
                Abbrechen
              </button>
              <button
                className={`${styles.btn} ${styles.btnDanger}`}
                disabled={isFilterActive || isBusy}
                onClick={() => run(confirmation.command, confirmation.preview.confirmationToken)}
              >
                DNG-Dateien endgültig löschen
              </button>
            </div>
          </>
        )}
      </dialog>

      {summary && (
        <p role="status">{summary.renamed} Dateien umbenannt, {summary.deleted} DNG-Dateien gelöscht.</p>
      )}
      {error && (
        <div className={styles.errorBanner} role="alert">
          <strong>Fehler:</strong> {error}
          <button
            className={styles.dismissBtn}
            onClick={() => setError(null)}
            aria-label="Fehlermeldung schließen"
          >
            ✕
          </button>
        </div>
      )}
    </div>
  );
}
