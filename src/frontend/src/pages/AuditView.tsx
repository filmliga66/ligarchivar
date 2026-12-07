import { useInfiniteQuery, useQuery } from '@tanstack/react-query';
import { ApiError, getAuditOperation, getAuditPage, getRawJob } from '../api/archiveApi';
import type { AuditAction, AuditMode } from '../types/audit';
import { RawConversionResult } from '../components/RawConversionPanel';
import styles from './AuditView.module.css';

const dateFormat = new Intl.DateTimeFormat('de-DE', {
  dateStyle: 'medium',
  timeStyle: 'medium',
  timeZone: 'UTC',
});

const modes: Record<AuditMode, string> = {
  date: 'Nach Dateidatum',
  sequential: 'Fortlaufend',
  raw: 'RAW zu DNG',
  folder: 'Ordner umbenannt',
};

const actions: Record<AuditAction, string> = {
  rename: 'Umbenannt',
  delete: 'DNG gelöscht',
  'raw-verified': 'Bilddaten geprüft',
  'raw-samples-verified': 'Dekodierte Bildwerte geprüft',
  'raw-created': 'DNG erstellt',
  'raw-retained': 'RAW beibehalten oder Entfernung nicht bestätigt',
  'raw-removal-pending': 'RAW-Entfernung vorbereitet',
  'raw-removed': 'RAW entfernt',
  'raw-skipped': 'Übersprungen',
  'raw-failed': 'Konvertierung fehlgeschlagen',
  'raw-interrupted': 'Konvertierung unterbrochen',
};

function AuditList() {
  const query = useInfiniteQuery({
    queryKey: ['audit', 'list'],
    queryFn: ({ pageParam }) => getAuditPage(pageParam),
    initialPageParam: null as number | null,
    getNextPageParam: (page) => page.nextBefore,
    retry: false,
  });
  const operations = query.data?.pages.flatMap((page) => page.operations) ?? [];

  return (
    <>
      {query.isPending && <p role="status">Protokoll wird geladen…</p>}
      {query.isError && <p role="alert">{query.error.message}</p>}
      {query.isSuccess && operations.length === 0 && <p>Noch keine Vorgänge protokolliert.</p>}
      {operations.length > 0 && (
        <ul className={styles.operations}>
          {operations.map((operation) => (
            <li key={operation.operationId}>
              <a href={`/protokoll/${operation.operationId}`}>
                <time dateTime={operation.startedUtc}>{dateFormat.format(new Date(operation.startedUtc))} UTC</time>
              </a>
              <span>
                {operation.account} · {modes[operation.renameMode]} · {operation.entryCount}{' '}
                {operation.renameMode === 'raw' ? 'Protokolleinträge'
                  : operation.renameMode === 'folder' ? 'Ordneränderung' : 'Dateiänderungen'}
              </span>
              <code>{operation.operationId}</code>
            </li>
          ))}
        </ul>
      )}
      {query.hasNextPage && (
        <button type="button" disabled={query.isFetchingNextPage} onClick={() => void query.fetchNextPage()}>
          {query.isFetchingNextPage ? 'Laden…' : 'Ältere Vorgänge laden'}
        </button>
      )}
    </>
  );
}

function AuditOperation({ operationId }: { operationId: string }) {
  const query = useQuery({
    queryKey: ['audit', 'operation', operationId],
    queryFn: () => getAuditOperation(operationId),
    retry: false,
  });
  const first = query.data?.[0];
  const eventPath = first?.renameMode === 'raw' ? first.sourcePath.slice(0, first.sourcePath.lastIndexOf('/')) : null;
  const raw = useQuery({
    queryKey: ['audit', 'raw', operationId],
    queryFn: ({ signal }) => getRawJob(eventPath!, signal, operationId),
    enabled: eventPath !== null,
    retry: false,
  });

  return (
    <>
      <a href="/protokoll">Alle Vorgänge</a>
      <h2>Vorgang <code>{operationId}</code></h2>
      {query.isPending && <p role="status">Vorgang wird geladen…</p>}
      {query.isError && (
        <p role="alert">
          {query.error instanceof ApiError && query.error.status === 404
            ? 'Vorgang nicht im Protokoll gefunden.'
            : query.error.message}
        </p>
      )}
      {query.data && first && (
        <>
          <p>{first.account} · {modes[first.renameMode]}</p>
          {raw.data && <RawConversionResult job={raw.data} />}
          <div className={styles.table}>
            <table aria-label={first.renameMode === 'folder' ? 'Protokollierte Ordneränderung' : 'Protokollierte Dateiänderungen'}>
              <thead>
                <tr><th>Zeit (UTC)</th><th>Aktion</th><th>Quellpfad</th><th>Zielpfad</th></tr>
              </thead>
              <tbody>
                {query.data.map((entry, index) => (
                  <tr key={`${entry.sourcePath}-${index}`}>
                    <td><time dateTime={entry.timestampUtc}>{dateFormat.format(new Date(entry.timestampUtc))}</time></td>
                    <td>{actions[entry.action]}</td>
                    <td>{entry.sourcePath}</td>
                    <td>{entry.destinationPath ?? '—'}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </>
      )}
    </>
  );
}

export function AuditView({ operationId }: { operationId?: string }) {
  return (
    <main className={styles.content}>
      <h1>Protokoll</h1>
      {operationId ? <AuditOperation operationId={operationId} /> : <AuditList />}
    </main>
  );
}
