import { useEffect, useRef, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { cancelRawConversion, getRawJob, getRawPreview, startRawConversion } from '../api/archiveApi';
import type { RawConversionFile, RawConversionJob, RawConversionPreview } from '../types/rawConversion';
import styles from './RawConversionPanel.module.css';

const fileLabels: Record<RawConversionFile['state'], string> = {
  pending: 'Ausstehend',
  verified: 'Bilddaten geprüft',
  created: 'DNG erstellt',
  skipped: 'Übersprungen',
  failed: 'Fehlgeschlagen',
  interrupted: 'Unterbrochen',
};

const sourceLabels: Record<RawConversionFile['sourceStatus'], string> = {
  retained: 'RAW erhalten',
  removing: 'Entfernung vorbereitet',
  removed: 'RAW entfernt',
  unknown: 'RAW-Status nicht sicher feststellbar',
};

const jobLabels: Record<RawConversionJob['state'], string> = {
  running: 'Konvertierung läuft',
  completed: 'Konvertierung abgeschlossen',
  cancelled: 'Konvertierung abgebrochen',
  interrupted: 'Konvertierung unterbrochen',
};

export function RawConversionResult({ job }: { job: RawConversionJob }) {
  const created = job.files.filter(file => file.state === 'created').length;
  const skipped = job.files.filter(file => file.state === 'skipped').length;
  const failed = job.files.filter(file => file.state === 'failed' || file.state === 'interrupted').length;
  const finished = job.files.filter(file => file.state !== 'pending' && file.state !== 'verified'
    && file.sourceStatus !== 'removing').length;

  return (
    <>
      <p role="status">{jobLabels[job.state]} · {finished} von {job.files.length} Dateien</p>
      {job.state === 'running' && <progress aria-label="RAW-Fortschritt" value={finished} max={job.files.length} />}
      {job.state !== 'running' && <p>{created} erstellt · {skipped} übersprungen · {failed} fehlgeschlagen</p>}
      {job.message && <p role="alert">{job.message}</p>}
      <p>Konverter: {job.converterVersion}</p>
      <div className={styles.results}>
        <table aria-label="Ergebnis der RAW-Konvertierung">
          <thead><tr><th>RAW</th><th>DNG</th><th>Ergebnis</th><th>Quelle</th></tr></thead>
          <tbody>
            {job.files.map(file => (
              <tr key={file.sourceName}>
                <td>{file.sourceName}</td>
                <td>{file.targetName}</td>
                <td>
                  {fileLabels[file.state]}
                  {file.verification === 'samples' && <><br />Dekodierte Bildwerte geprüft</>}
                  {file.reason && <><br />{file.reason}</>}
                </td>
                <td>{sourceLabels[file.sourceStatus]}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </>
  );
}

export function RawConversionPanel({ eventPath }: { eventPath: string }) {
  const [open, setOpen] = useState(false);
  const [preview, setPreview] = useState<RawConversionPreview | null>(null);
  const refreshed = useRef<string | null>(null);
  const client = useQueryClient();
  const queryKey = ['raw-conversion', eventPath];
  const status = useQuery({
    queryKey,
    queryFn: ({ signal }) => getRawJob(eventPath, signal),
    enabled: open,
    refetchInterval: query => query.state.data?.state === 'running' ? 1000 : false,
    retry: false,
  });
  const job = status.data;

  useEffect(() => {
    if (job && job.state !== 'running' && refreshed.current !== job.id) {
      refreshed.current = job.id;
      void client.invalidateQueries({ queryKey: ['event', eventPath] });
      void client.invalidateQueries({ queryKey: ['archive-tree'] });
      void client.invalidateQueries({ queryKey: ['audit'] });
    }
  }, [client, eventPath, job]);

  const prepare = useMutation({
    mutationFn: () => getRawPreview(eventPath),
    onSuccess: setPreview,
  });
  const cancel = useMutation({
    mutationFn: (id: string) => cancelRawConversion(eventPath, id),
    onSuccess: () => { void status.refetch(); },
  });
  const start = useMutation({
    mutationFn: (confirmationToken: string) => startRawConversion(eventPath, confirmationToken),
    onSuccess: job => {
      setPreview(null);
      cancel.reset();
      client.setQueryData(queryKey, job);
    },
    onError: () => { void status.refetch(); },
  });

  function prepareNewPreview() {
    setPreview(null);
    start.reset();
    prepare.mutate();
  }

  const running = job?.state === 'running';
  const candidates = preview?.candidates ?? [];
  const canStart = candidates.some(candidate => candidate.exclusionReason === null);
  const mayRemove = candidates.some(candidate => candidate.removeOriginal);
  const error = prepare.error ?? start.error ?? cancel.error ?? status.error;

  return (
    <section className={styles.panel} aria-label="RAW-Konvertierung">
      <button type="button" onClick={() => setOpen(!open)} aria-expanded={open}>RAW zu DNG</button>
      {open && (
        <>
          {status.isPending && <p role="status">Laufstatus wird geladen…</p>}
          {error && <p role="alert">{error.message}</p>}
          {!running && (
            <button type="button" onClick={prepareNewPreview} disabled={prepare.isPending || start.isPending}>
              {prepare.isPending ? 'Dateien werden geprüft…' : 'Vorschau erstellen'}
            </button>
          )}
          {preview && !running && (
            <>
              <p>{candidates.length === 0 ? 'Keine Kamera-RAW-Dateien in dieser Veranstaltung.'
                : `${candidates.length} Kandidaten · ${candidates.filter(candidate => !candidate.exclusionReason).length} zur Konvertierung`}</p>
              {candidates.length > 0 && (
                <div className={styles.results}>
                  <table aria-label="RAW-Konvertierungsvorschau">
                    <thead><tr><th>RAW</th><th>DNG</th><th>Quelle nach erfolgreicher Prüfung</th></tr></thead>
                    <tbody>
                      {candidates.map(candidate => (
                        <tr key={candidate.sourceName}>
                          <td>{candidate.sourceName}</td>
                          <td>{candidate.targetName}</td>
                          <td>{candidate.exclusionReason ?? (candidate.removeOriginal ? 'Kann nach vollständiger Prüfung entfernt werden' : 'Bleibt erhalten')}</td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              )}
              {mayRemove && <p>Nur RAW-Originale mit vollständig geprüftem und freigegebenem Sensorlayout werden dauerhaft entfernt. Das DNG enthält keine Kopie des Originals.</p>}
              {canStart && (
                <button type="button" disabled={start.isPending || start.isError}
                  onClick={() => start.mutate(preview.confirmationToken)}>
                  {mayRemove ? 'Konvertieren und RAW-Originale entfernen' : 'Konvertieren und RAW-Originale behalten'}
                </button>
              )}
            </>
          )}
          {job && (
            <>
              <RawConversionResult job={job} />
              {running && (
                <button type="button" disabled={cancel.isPending || cancel.isSuccess}
                  onClick={() => cancel.mutate(job.id)}>
                  {cancel.isSuccess ? 'Abbruch angefordert' : 'Lauf abbrechen'}
                </button>
              )}
              {job.files.some(file => file.state !== 'pending') && <a href={`/protokoll/${job.id}`}>Konvertierungsprotokoll</a>}
            </>
          )}
        </>
      )}
    </section>
  );
}
