import { useMemo, useState } from 'react';
import type { TreeNodeDto } from '../types/archive';
import type { OverviewSelection } from '../types/yearOverview';
import { FolderRenameDialog } from './FolderRenameDialog';
import styles from './ArchiveTree.module.css';

interface ArchiveTreeProps {
  nodes: TreeNodeDto[];
  selectedPath: string | null;
  onSelectEvent: (path: string) => void;
  onSelectOverview: (selection: OverviewSelection) => void;
  onFolderRenamed: (oldPath: string, newPath: string) => void;
  onCheckClub: (club: TreeNodeDto) => void;
  onCheckArchive: () => void;
  onReload: (openClubs: TreeNodeDto[]) => void;
  isReloading: boolean;
  isCheckingArchive: boolean;
  hasTreeReloadError: boolean;
}

const compareNames = new Intl.Collator('de', { numeric: true }).compare;

function sortTree(nodes: readonly TreeNodeDto[]): TreeNodeDto[] {
  return [...nodes]
    .sort((a, b) => compareNames(a.name, b.name))
    .map((node) => node.children ? { ...node, children: sortTree(node.children) } : node);
}

function collectBranchPaths(nodes: TreeNodeDto[]): string[] {
  const paths: string[] = [];
  for (const node of nodes) {
    if (node.children && node.children.length > 0) {
      paths.push(node.path);
      paths.push(...collectBranchPaths(node.children));
    }
  }
  return paths;
}

function openClubs(nodes: TreeNodeDto[], expandedPaths: ReadonlySet<string>): TreeNodeDto[] {
  return nodes.flatMap(node => {
    if (!expandedPaths.has(node.path) || !node.children) return [];
    return node.nodeType === 'club' ? [node] : openClubs(node.children, expandedPaths);
  });
}

export function ArchiveTree({
  nodes, selectedPath, onSelectEvent, onSelectOverview, onFolderRenamed, onCheckClub, onCheckArchive, onReload,
  isReloading, isCheckingArchive, hasTreeReloadError,
}: ArchiveTreeProps) {
  const [expandedPaths, setExpandedPaths] = useState<ReadonlySet<string>>(new Set());
  const [renameTarget, setRenameTarget] = useState<TreeNodeDto | null>(null);
  const sortedNodes = useMemo(() => sortTree(nodes), [nodes]);

  function handleToggle(node: TreeNodeDto) {
    const next = new Set(expandedPaths);
    if (next.has(node.path)) {
      next.delete(node.path);
    } else {
      next.add(node.path);
      if (node.nodeType === 'club') onCheckClub(node);
    }
    setExpandedPaths(next);
  }

  function handleExpandAll() {
    setExpandedPaths(new Set(collectBranchPaths(nodes)));
  }

  function handleCollapseAll() {
    setExpandedPaths(new Set());
  }

  return (
    <div>
      <div className={styles.treeControls}>
        <button
          className={styles.treeBtn}
          onClick={handleExpandAll}
          title="Alle aufklappen"
        >
          ▾ Alle
        </button>
        <button
          className={styles.treeBtn}
          onClick={handleCollapseAll}
          title="Alle zuklappen"
        >
          ▸ Keine
        </button>
        <button
          className={styles.treeBtn}
          onClick={() => onReload(openClubs(nodes, expandedPaths))}
          disabled={isReloading}
          title="Archiv neu laden"
        >
          {isReloading ? 'Laden…' : 'Neu laden'}
        </button>
        <button className={styles.treeBtn} onClick={onCheckArchive} disabled={isCheckingArchive || isReloading}>
          {isCheckingArchive ? 'Archiv wird geprüft…' : 'Archiv prüfen'}
        </button>
      </div>
      <ul className={styles.tree} role="tree">
        {sortedNodes.map((node) => (
          <TreeNode
            key={node.path}
            node={node}
            selectedPath={selectedPath}
            onSelectEvent={onSelectEvent}
            onSelectOverview={onSelectOverview}
            onRename={setRenameTarget}
            expandedPaths={expandedPaths}
            onToggle={handleToggle}
            isReloading={isReloading}
            hasTreeReloadError={hasTreeReloadError}
            depth={0}
          />
        ))}
      </ul>
      {renameTarget && (
        <FolderRenameDialog
          name={renameTarget.name}
          path={renameTarget.path}
          onClose={() => setRenameTarget(null)}
          onRenamed={onFolderRenamed}
        />
      )}
    </div>
  );
}

interface TreeNodeProps {
  node: TreeNodeDto;
  selectedPath: string | null;
  onSelectEvent: (path: string) => void;
  onSelectOverview: (selection: OverviewSelection) => void;
  onRename: (node: TreeNodeDto) => void;
  expandedPaths: ReadonlySet<string>;
  onToggle: (node: TreeNodeDto) => void;
  isReloading: boolean;
  hasTreeReloadError: boolean;
  depth: number;
}

function TreeNode({
  node, selectedPath, onSelectEvent, onSelectOverview, onRename, expandedPaths, onToggle,
  isReloading, hasTreeReloadError, depth,
}: TreeNodeProps) {
  const expanded = expandedPaths.has(node.path);
  const hasChildren = node.children && node.children.length > 0;
  const isSelected = node.path === selectedPath;
  const isEvent = node.nodeType === 'event';
  const isContentCheckable = node.nodeType !== 'ignored' && node.nodeType !== 'invalid';
  const uncheckedCount = node.uncheckedEventCount ?? 0;
  const contentProblemCount = node.contentProblemCount ?? 0;
  const pending = (node.pendingEventCount ?? 0) > 0;
  const checking = (node.checkingEventCount ?? 0) > 0;
  const incomplete = pending || checking || uncheckedCount > 0;
  const showContentProblems = isContentCheckable && !isReloading && !hasTreeReloadError && contentProblemCount > 0;
  const showUnchecked = isContentCheckable && (hasTreeReloadError || uncheckedCount > 0);
  const uncheckedTitle = hasTreeReloadError
    ? 'Archivbaum konnte nicht neu geladen werden'
    : isEvent
      ? 'Inhalt dieses Ordners konnte nicht geprüft werden'
      : `${uncheckedCount} Veranstaltungsordner konnten nicht geprüft werden`;
  const asset = node.path.split('/')[0];
  const overview = node.nodeType === 'year' && (asset === 'Digitalfoto' || asset === 'Video')
    ? { path: node.path, year: node.name, medium: asset } as const
    : null;

  function handleClick() {
    if (isEvent) {
      onSelectEvent(node.path);
    } else if (hasChildren) {
      onToggle(node);
    }
  }

  function handleKeyDown(e: React.KeyboardEvent) {
    if (e.key === 'Enter' || e.key === ' ') {
      e.preventDefault();
      handleClick();
    }
  }

  const itemClasses = [
    styles.nodeItem,
    !node.isValid ? styles.invalid : '',
    node.nodeType === 'ignored' ? styles.ignored : '',
    isSelected ? styles.selected : '',
    isEvent ? styles.event : '',
  ]
    .filter(Boolean)
    .join(' ');

  const labelClasses = [
    styles.nodeLabel,
    hasChildren || isEvent ? styles.clickable : '',
  ]
    .filter(Boolean)
    .join(' ');

  return (
    <li
      className={itemClasses}
      role="treeitem"
      aria-expanded={hasChildren ? expanded : undefined}
      aria-selected={isEvent || overview ? isSelected : undefined}
    >
      <div className={styles.nodeRow}>
        <span
          className={labelClasses}
          onClick={handleClick}
          onKeyDown={handleKeyDown}
          tabIndex={hasChildren || isEvent ? 0 : -1}
          style={{ paddingLeft: `${depth * 1.25}rem` }}
        >
          {hasChildren && (
            <span className={styles.toggle} aria-hidden>
              {expanded ? '▾' : '▸'}
            </span>
          )}
          {!hasChildren && <span className={styles.togglePlaceholder} aria-hidden />}
          <span className={styles.nodeName}>{node.name}</span>
          {!node.isValid && node.nodeType !== 'ignored' && (
            <span className={styles.badge} title="Ungültig: Ordnername">! Ordner</span>
          )}
          {showContentProblems && (
            <span
              className={styles.badgeWarning}
              title={isEvent
                ? `${contentProblemCount} Inhaltsproblem${contentProblemCount === 1 ? '' : 'e'} in diesem Veranstaltungsordner`
                : `${contentProblemCount} Veranstaltungsordner mit Inhaltsproblemen`}
            >
              ⚠ {contentProblemCount} {isEvent ? 'Inhalt' : 'Ordner'}{incomplete && ' (Teilprüfung)'}
            </span>
          )}
          {isContentCheckable && (checking || pending) && (
            <span className={styles.badgeUnchecked}>
              {checking ? 'Prüfung läuft…' : 'Prüfung ausstehend'}
            </span>
          )}
          {showUnchecked && (
            <span className={styles.badgeUnchecked} title={uncheckedTitle}>
              ? Nicht geprüft
            </span>
          )}
        </span>
        {overview && (
          <button
            type="button"
            className={styles.treeBtn}
            aria-label={`Jahresübersicht ${overview.medium} ${overview.year}`}
            onClick={() => onSelectOverview(overview)}
          >
            Jahresübersicht
          </button>
        )}
        {isEvent && (
          <button
            type="button"
            className={styles.treeBtn}
            title="Ordner umbenennen"
            aria-label={`Ordner umbenennen: ${node.name}`}
            onClick={() => onRename(node)}
          >
            <span aria-hidden="true">✎</span>
          </button>
        )}
      </div>

      {hasChildren && expanded && (
        <ul className={styles.subtree} role="group">
          {node.children!.map((child) => (
            <TreeNode
              key={child.path}
              node={child}
              selectedPath={selectedPath}
              onSelectEvent={onSelectEvent}
              onSelectOverview={onSelectOverview}
              onRename={onRename}
              expandedPaths={expandedPaths}
              onToggle={onToggle}
              isReloading={isReloading}
              hasTreeReloadError={hasTreeReloadError}
              depth={depth + 1}
            />
          ))}
        </ul>
      )}
    </li>
  );
}
