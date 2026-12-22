import { useState, useCallback, useMemo, useRef, type RefObject } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { appVersion } from '../appVersion';
import { getTree, getEvent, logout, UnauthorizedError } from '../api/archiveApi';
import type { EventDetailDto, TreeNodeDto } from '../types/archive';
import type { OverviewSelection } from '../types/yearOverview';
import { ArchiveSplitView } from '../components/ArchiveSplitView';
import { ArchiveTree } from '../components/ArchiveTree';
import { FileList, type SortMode } from '../components/FileList';
import { RawConversionPanel } from '../components/RawConversionPanel';
import { RenameControls } from '../components/RenameControls';
import { YearOverviewPanel } from '../components/YearOverviewPanel';
import { applyContentChecks, eventPaths, useArchiveContent, type SelectedEventCheck } from '../hooks/useArchiveContent';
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
        <div className={styles.brand}>
          <span>LigArchivar</span>
          <span className={styles.version}>Version {appVersion}</span>
        </div>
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

function archiveClubs(tree: TreeNodeDto[] | undefined): TreeNodeDto[] {
  return tree?.flatMap(asset => asset.children ?? []).flatMap(year => year.children ?? []) ?? [];
}

function ArchiveView({ cancelOverview }: { cancelOverview: RefObject<(() => Promise<void>) | null> }) {
  const [selectedPath, setSelectedPath] = useState<string | null>(null);
  const [overview, setOverview] = useState<(OverviewSelection & { request: number }) | null>(null);
  const [sortMode, setSortMode] = useState<SortMode>('name');
  const [onlyProblems, setOnlyProblems] = useState(false);
  const [fileOrder, setFileOrder] = useState<string[]>([]);
  const queryClient = useQueryClient();

  const content = useArchiveContent();
  const [archiveCheckError, setArchiveCheckError] = useState<string | null>(null);

  // ── Tree query ──────────────────────────────────────────────────────────────
  const treeQuery = useQuery({
    queryKey: ['archive-tree'] as const,
    queryFn: ({ signal }) => getTree({ includeContent: false, signal }),
    staleTime: 30_000,
    retry: (failureCount, error) => {
      if (error instanceof UnauthorizedError) return false;
      return failureCount < 2;
    },
  });

  // ── Event detail query ──────────────────────────────────────────────────────
  const eventQuery = useQuery({
    queryKey: ['event', selectedPath] as const,
    queryFn: ({ signal }) => getEvent(selectedPath!, signal),
    enabled: selectedPath != null,
    staleTime: 10_000,
    retry: (failureCount, error) => {
      if (error instanceof UnauthorizedError) return false;
      return failureCount < 2;
    },
  });

  const selectedEvent = useMemo<SelectedEventCheck | undefined>(() => selectedPath === null ? undefined : {
    path: selectedPath,
    detail: eventQuery.data,
    updatedAt: eventQuery.dataUpdatedAt,
    errorUpdatedAt: eventQuery.errorUpdatedAt,
    isFetching: eventQuery.isFetching,
    isError: eventQuery.isError,
  }, [selectedPath, eventQuery.data, eventQuery.dataUpdatedAt, eventQuery.errorUpdatedAt,
    eventQuery.isFetching, eventQuery.isError]);
  const nodes = useMemo(() => treeQuery.data
    && applyContentChecks(treeQuery.data, content.results, content.checking, selectedEvent),
  [treeQuery.data, content.results, content.checking, selectedEvent]);

  function handleSelectEvent(path: string) {
    content.rememberEvent(selectedEvent);
    setOverview(null);
    setSelectedPath(path);
    setEventError(null);
  }

  function handleSelectOverview(selection: OverviewSelection) {
    content.rememberEvent(selectedEvent);
    setSelectedPath(null);
    setEventError(null);
    setOverview(previous => ({ ...selection, request: (previous?.request ?? 0) + 1 }));
  }

  function handleRenamed(updated: EventDetailDto) {
    content.forgetEvent(updated.path);
    const queryKey = ['event', updated.path] as const;
    void queryClient.cancelQueries({ queryKey, exact: true });
    queryClient.setQueryData(queryKey, updated);
    content.rememberEvent({
      path: updated.path, detail: updated, updatedAt: Date.now(), errorUpdatedAt: 0, isFetching: false, isError: false,
    });
  }

  function handleFolderRenamed(oldPath: string, newPath: string) {
    if (oldPath === newPath) return;
    const clubPath = oldPath.slice(0, oldPath.lastIndexOf('/'));
    const restartArchive = content.cancelChecks(clubPath);
    content.forgetEvent(oldPath);
    content.forgetEvent(newPath);
    void queryClient.cancelQueries({ queryKey: ['event', oldPath], exact: true });
    queryClient.removeQueries({ queryKey: ['event', newPath], exact: true, type: 'inactive' });
    setSelectedPath(current => current === oldPath ? newPath : current);
    void treeQuery.refetch();

    function pathsAfterRename(nodes?: TreeNodeDto[]) {
      return [...eventPaths(nodes).filter(path => path !== oldPath), newPath];
    }

    if (restartArchive) {
      void handleCheckArchive(pathsAfterRename(treeQuery.data));
    } else {
      const club = archiveClubs(treeQuery.data).find(node => node.path === clubPath);
      if (club && (content.wasRequested(clubPath) || content.results.has(oldPath))) {
        void content.check(pathsAfterRename(club.children ?? undefined), clubPath);
      }
    }
  }

  async function refreshSelectedEvent() {
    if (!selectedPath) return;
    content.forgetEvent(selectedPath);
    await queryClient.cancelQueries({ queryKey: ['event', selectedPath], exact: true });
    void eventQuery.refetch();
  }

  async function handleReload(openClubs: TreeNodeDto[]) {
    setArchiveCheckError(null);
    const clubsToCheck = new Set(openClubs.filter(club => content.wasRequested(club.path)).map(club => club.path));
    const version = content.reset();
    void queryClient.invalidateQueries({ queryKey: ['event'], refetchType: 'none' });
    void refreshSelectedEvent();

    const refreshed = await treeQuery.refetch();
    if (!refreshed.isSuccess || !content.isCurrentRefresh(version)) return;
    for (const club of archiveClubs(refreshed.data)) {
      if (clubsToCheck.has(club.path)) void content.check(eventPaths(club.children ?? undefined), club.path);
    }
  }

  async function handleCheckArchive(expectedPaths = eventPaths(treeQuery.data)) {
    setArchiveCheckError(null);
    try {
      await content.check(expectedPaths, null, checked => {
        queryClient.setQueryData(['archive-tree'], checked);
      });
    } catch {
      setArchiveCheckError('Die Inhaltsprüfung des Archivs ist fehlgeschlagen.');
    }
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
        {archiveCheckError && <p className={styles.errorText} role="alert">{archiveCheckError}</p>}
        {nodes && (
          <ArchiveTree
            nodes={nodes}
            selectedPath={overview?.path ?? selectedPath}
            onSelectEvent={handleSelectEvent}
            onSelectOverview={handleSelectOverview}
            onFolderRenamed={handleFolderRenamed}
            onCheckClub={club => { void content.check(eventPaths(club.children ?? undefined), club.path); }}
            onCheckArchive={() => { void handleCheckArchive(); }}
            onReload={handleReload}
            isReloading={treeQuery.isFetching}
            isCheckingArchive={content.checking.has(null)}
            hasTreeReloadError={treeQuery.isError}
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
              onReload={refreshSelectedEvent}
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
