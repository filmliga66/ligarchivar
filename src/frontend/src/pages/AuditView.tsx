import { useInfiniteQuery, useQuery } from '@tanstack/react-query';
import { ApiError, getAuditOperation, getAuditPage } from '../api/archiveApi';
import type { RenameMode } from '../types/audit';
import styles from './AuditView.module.css';

const dateFormat = new Intl.DateTimeFormat('de-DE', {
  dateStyle: 'medium',
  timeStyle: 'medium',
  timeZone: 'UTC',
});

function modeLabel(mode: RenameMode) {
  return mode === 'date' ? 'Nach Dateidatum' : 'Fortlaufend';
}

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
              <span>{operation.account} · {modeLabel(operation.renameMode)} · {operation.entryCount} Dateiänderungen</span>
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
      {query.data && (
        <>
          <p>{query.data[0].account} · {modeLabel(query.data[0].renameMode)}</p>
          <div className={styles.table}>
            <table aria-label="Protokollierte Dateiänderungen">
              <thead>
                <tr><th>Zeit (UTC)</th><th>Aktion</th><th>Quellpfad</th><th>Zielpfad</th></tr>
              </thead>
              <tbody>
                {query.data.map((entry) => (
                  <tr key={entry.sourcePath}>
                    <td><time dateTime={entry.timestampUtc}>{dateFormat.format(new Date(entry.timestampUtc))}</time></td>
                    <td>{entry.action === 'delete' ? 'DNG gelöscht' : 'Umbenannt'}</td>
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
