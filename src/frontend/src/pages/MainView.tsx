import { useState, useCallback, useRef, type RefObject } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { getTree, getEvent, logout, UnauthorizedError } from '../api/archiveApi';
import type { EventDetailDto } from '../types/archive';
import type { OverviewSelection } from '../types/yearOverview';
import { ArchiveSplitView } from '../components/ArchiveSplitView';
import { ArchiveTree } from '../components/ArchiveTree';
import { FileList, type SortMode } from '../components/FileList';
import { RawConversionPanel } from '../components/RawConversionPanel';
import { RenameControls } from '../components/RenameControls';
import { YearOverviewPanel } from '../components/YearOverviewPanel';
import { AuditView } from './AuditView';
import styles from './MainView.module.css';

interface MainViewProps {
  onLoggedOut: () => void;
}

export function MainView({ onLoggedOut }: MainViewProps) {
  const auditPath = /^\/protokoll(?:\/([^/]+))?\/?$/.exec(window.location.pathname);
  const cancelOverview = useRef<(() => Promise<void>) | null>(null);

  async function handleLogout() {
    try {
      await cancelOverview.current?.();
      await logout();
    } finally {
      onLoggedOut();
    }
  }

  return (
    <div className={styles.layout}>
      <header className={styles.header}>
        <span className={styles.brand}>LigArchivar</span>
        <div className={styles.headerActions}>
          <a className={styles.headerAction} href={auditPath ? '/' : '/protokoll'}>
            {auditPath ? 'Archiv' : 'Protokoll'}
          </a>
          <button className={styles.headerAction} onClick={handleLogout}>Abmelden</button>
        </div>
      </header>
      {auditPath ? <AuditView operationId={auditPath[1]} /> : <ArchiveView cancelOverview={cancelOverview} />}
    </div>
  );
}

function ArchiveView({ cancelOverview }: { cancelOverview: RefObject<(() => Promise<void>) | null> }) {
  const [selectedPath, setSelectedPath] = useState<string | null>(null);
  const [overview, setOverview] = useState<(OverviewSelection & { request: number }) | null>(null);
  const [sortMode, setSortMode] = useState<SortMode>('name');
  const [onlyProblems, setOnlyProblems] = useState(false);
  const [fileOrder, setFileOrder] = useState<string[]>([]);
  const queryClient = useQueryClient();

  // ── Tree query ──────────────────────────────────────────────────────────────
  const treeQuery = useQuery({
    queryKey: ['archive-tree'] as const,
    queryFn: () => getTree(),
    staleTime: 30_000,
    retry: (failureCount, error) => {
      if (error instanceof UnauthorizedError) return false;
      return failureCount < 2;
    },
  });

  // ── Event detail query ──────────────────────────────────────────────────────
  const eventQuery = useQuery({
    queryKey: ['event', selectedPath] as const,
    queryFn: () => getEvent(selectedPath!),
    enabled: selectedPath != null,
    staleTime: 10_000,
    retry: (failureCount, error) => {
      if (error instanceof UnauthorizedError) return false;
      return failureCount < 2;
    },
  });

  function handleSelectEvent(path: string) {
    setOverview(null);
    setSelectedPath(path);
    setEventError(null);
  }

  function handleSelectOverview(selection: OverviewSelection) {
    setSelectedPath(null);
    setEventError(null);
    setOverview(previous => ({ ...selection, request: (previous?.request ?? 0) + 1 }));
  }

  function handleRenamed(updated: EventDetailDto) {
    // Write the rename result directly into the query cache so the UI
    // updates immediately without a round-trip, then refresh the tree.
    queryClient.setQueryData(['event', selectedPath], updated);
    void treeQuery.refetch();
  }

  function handleFolderRenamed(oldPath: string, newPath: string) {
    // The destination may be cached from a previously renamed or removed event.
    queryClient.removeQueries({ queryKey: ['event', newPath], exact: true, type: 'inactive' });
    setSelectedPath(current => current === oldPath ? newPath : current);
    void treeQuery.refetch();
  }

  function handleReload() {
    void treeQuery.refetch();
    if (selectedPath) void eventQuery.refetch();
  }

  const handleOrderChange = useCallback((order: string[]) => {
    setFileOrder(order);
  }, []);

  const [eventError, setEventError] = useState<string | null>(null);

  const eventErrorMsg = eventQuery.error instanceof Error
    ? eventQuery.error.message
    : eventQuery.error
    ? 'Fehler beim Laden der Veranstaltung.'
    : eventError;

  const treeErrorMsg = treeQuery.error instanceof Error
    ? treeQuery.error.message
    : treeQuery.error
    ? 'Fehler beim Laden des Archivs.'
    : null;

  const eventDetail: EventDetailDto | undefined = eventQuery.data;

  return (
    <ArchiveSplitView sidebar={(
      <>
        {treeQuery.isLoading && <p className={styles.loading}>Archiv wird geladen…</p>}
        {treeErrorMsg && <p className={styles.errorText}>{treeErrorMsg}</p>}
        {treeQuery.data && (
          <ArchiveTree
            nodes={treeQuery.data}
            selectedPath={overview?.path ?? selectedPath}
            onSelectEvent={handleSelectEvent}
            onSelectOverview={handleSelectOverview}
            onFolderRenamed={handleFolderRenamed}
            onReload={handleReload}
            isReloading={treeQuery.isFetching || eventQuery.isFetching}
            isTreeReloading={treeQuery.isFetching || eventQuery.isFetching}
            hasTreeReloadError={treeQuery.isError || eventQuery.isError}
          />
        )}
      </>
    )}>
      {overview && <YearOverviewPanel key={overview.request} selection={overview} cancelRef={cancelOverview} />}
      {!selectedPath && !overview && <p className={styles.hint}>Veranstaltung im Baum auswählen.</p>}
      {selectedPath && eventQuery.isLoading && !eventDetail && (
        <p className={styles.loading}>Veranstaltung wird geladen…</p>
      )}
      {eventErrorMsg && <p className={styles.errorText}>{eventErrorMsg}</p>}
      {eventDetail && (
        <div className={styles.eventPanel}>
          <div className={styles.renameSection}>
            <RenameControls
              key={eventDetail.path}
              event={eventDetail}
              fileOrder={fileOrder}
              onRenamed={handleRenamed}
              onReload={handleReload}
              isFilterActive={onlyProblems}
            />
          </div>
          {eventDetail.filePrefix && <RawConversionPanel key={eventDetail.path} eventPath={eventDetail.path} />}
          <div className={styles.fileSection}>
            <FileList
              event={eventDetail}
              sortMode={sortMode}
              onSortChange={setSortMode}
              onOrderChange={handleOrderChange}
              onlyProblems={onlyProblems}
              onOnlyProblemsChange={setOnlyProblems}
              isLoading={eventQuery.isFetching}
              hasError={Boolean(eventErrorMsg)}
            />
          </div>
        </div>
      )}
    </ArchiveSplitView>
  );
}
