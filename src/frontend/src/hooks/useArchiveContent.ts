import { useEffect, useRef, useState } from 'react';
import { getTree } from '../api/archiveApi';
import type { EventDetailDto, TreeNodeDto } from '../types/archive';

type EventCheck = { status: 'checked' | 'unchecked'; problems: number; started: number; completed: number };

interface ContentRequest {
  controller: AbortController;
  skippedEvents: Set<string>;
}

export interface SelectedEventCheck {
  path: string;
  detail?: EventDetailDto;
  updatedAt: number;
  errorUpdatedAt: number;
  isFetching: boolean;
  isError: boolean;
}

function* eventNodes(nodes: TreeNodeDto[]): Generator<TreeNodeDto> {
  for (const node of nodes) {
    if (node.nodeType === 'event') yield node;
    if (node.children) yield* eventNodes(node.children);
  }
}

export function eventPaths(nodes: TreeNodeDto[] = []): string[] {
  return Array.from(eventNodes(nodes), node => node.path);
}

export function useArchiveContent() {
  const [results, setResults] = useState<ReadonlyMap<string, EventCheck>>(new Map());
  const [checking, setChecking] = useState<ReadonlySet<string | null>>(new Set());
  const requests = useRef(new Map<string | null, ContentRequest>());
  const refresh = useRef({ version: 0 });
  const requestedClubs = useRef(new Set<string>());

  useEffect(() => {
    const active = requests.current;
    const lifecycle = refresh.current;
    return () => {
      for (const { controller } of active.values()) controller.abort();
      lifecycle.version++;
      active.clear();
    };
  }, []);

  function cancelChecks(clubPath?: string) {
    const checkingArchive = requests.current.has(null);
    for (const [path, { controller }] of requests.current) {
      if (!clubPath || path === null || path === clubPath) {
        controller.abort();
        requests.current.delete(path);
      }
    }
    setChecking(new Set(requests.current.keys()));
    return checkingArchive;
  }

  function storeResults(updates: ReadonlyMap<string, EventCheck>) {
    setResults(previous => {
      const next = new Map(previous);
      for (const [path, check] of updates) {
        if ((next.get(path)?.started ?? 0) <= check.started) next.set(path, check);
      }
      return next;
    });
  }

  async function check(expectedPaths: string[], clubPath: string | null, onArchiveChecked?: (tree: TreeNodeDto[]) => void) {
    if (clubPath !== null) requestedClubs.current.add(clubPath);
    if (requests.current.has(null) || requests.current.has(clubPath)) return;
    if (clubPath === null) cancelChecks();

    const controller = new AbortController();
    const skippedEvents = new Set<string>();
    const started = Date.now();
    const updates = new Map<string, EventCheck>();
    requests.current.set(clubPath, { controller, skippedEvents });
    setChecking(new Set(requests.current.keys()));

    try {
      const checked = await getTree({ path: clubPath ?? undefined, signal: controller.signal });
      if (controller.signal.aborted) return;

      const completed = Date.now();
      for (const node of eventNodes(checked)) {
        const status = node.contentCheckStatus === 'unchecked' ? 'unchecked' : 'checked';
        updates.set(node.path, { status, problems: node.contentProblemCount ?? 0, started, completed });
      }
      onArchiveChecked?.(checked);
    } catch (error) {
      if (controller.signal.aborted) return;
      if (clubPath === null) throw error;
    } finally {
      if (!controller.signal.aborted) {
        const failure: EventCheck = { status: 'unchecked', problems: 0, started, completed: Date.now() };
        for (const path of expectedPaths) {
          if (!updates.has(path)) updates.set(path, failure);
        }
        // A rename or detail refresh can supersede one event while the rest of the scan finishes.
        for (const path of skippedEvents) updates.delete(path);
        storeResults(updates);
        requests.current.delete(clubPath);
        setChecking(new Set(requests.current.keys()));
      }
    }
  }

  function reset() {
    cancelChecks();
    setResults(new Map());
    return ++refresh.current.version;
  }

  function forgetEvent(path: string) {
    for (const request of requests.current.values()) request.skippedEvents.add(path);
    setResults(previous => {
      const next = new Map(previous);
      next.delete(path);
      return next;
    });
  }

  function rememberEvent(event: SelectedEventCheck | undefined) {
    if (!event || event.isFetching || event.isError || !event.detail?.problemSummary) return;
    storeResults(new Map([[event.path, {
      status: 'checked',
      problems: event.detail.problemSummary.problemEntryCount,
      started: event.updatedAt,
      completed: event.updatedAt,
    }]]));
  }

  return {
    results, checking, check, reset, cancelChecks, forgetEvent, rememberEvent,
    isCurrentRefresh: (version: number) => version === refresh.current.version,
    wasRequested: (path: string) => requestedClubs.current.has(path),
  };
}

export function applyContentChecks(
  nodes: TreeNodeDto[],
  results: ReadonlyMap<string, EventCheck>,
  checking: ReadonlySet<string | null>,
  selectedEvent?: SelectedEventCheck,
  checkingAncestor = checking.has(null),
): TreeNodeDto[] {
  return nodes.map(node => {
    if (node.nodeType === 'event') {
      const currentEvent = selectedEvent?.path === node.path ? selectedEvent : undefined;
      const previous = results.get(node.path);
      const summary = currentEvent && currentEvent.updatedAt >= (previous?.started ?? 0)
        ? currentEvent.detail?.problemSummary
        : undefined;
      const hasNewerError = currentEvent?.isError && currentEvent.errorUpdatedAt > (previous?.completed ?? 0);
      const contentCheckStatus = currentEvent?.isFetching || checkingAncestor ? 'checking'
        : hasNewerError ? 'unchecked'
        : summary ? 'checked'
        : previous?.status ?? 'pending';
      const contentProblemCount = contentCheckStatus === 'checked'
        ? summary?.problemEntryCount ?? previous?.problems ?? 0
        : 0;
      return {
        ...node, contentCheckStatus, contentProblemCount,
        uncheckedEventCount: Number(contentCheckStatus === 'unchecked'),
        pendingEventCount: Number(contentCheckStatus === 'pending'),
        checkingEventCount: Number(contentCheckStatus === 'checking'),
      };
    }

    if (!node.children) return node;
    const children = applyContentChecks(
      node.children, results, checking, selectedEvent, checkingAncestor || checking.has(node.path),
    );
    let contentProblemCount = 0;
    let uncheckedEventCount = 0;
    let pendingEventCount = 0;
    let checkingEventCount = 0;
    for (const child of children) {
      const childProblems = child.contentProblemCount ?? 0;
      contentProblemCount += child.nodeType === 'event' ? Number(childProblems > 0) : childProblems;
      uncheckedEventCount += child.uncheckedEventCount ?? 0;
      pendingEventCount += child.pendingEventCount ?? 0;
      checkingEventCount += child.checkingEventCount ?? 0;
    }
    return { ...node, children, contentProblemCount, uncheckedEventCount, pendingEventCount, checkingEventCount };
  });
}
