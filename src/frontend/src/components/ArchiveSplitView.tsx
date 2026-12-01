import { useEffect, useId, useRef, useState } from 'react';
import type { CSSProperties, KeyboardEvent, PointerEvent, ReactNode } from 'react';
import styles from './ArchiveSplitView.module.css';

const DEFAULT_WIDTH = 270;
const MIN_WIDTH = 180;
const MAX_WIDTH = 720;
const MIN_DETAIL_WIDTH = 320;
const KEYBOARD_STEP = 16;
const WIDTH_KEY = 'ligarchivar.archiveTreeWidth';

function readWidth() {
  try {
    const width = Number(window.localStorage.getItem(WIDTH_KEY));
    if (Number.isInteger(width) && width >= MIN_WIDTH && width <= MAX_WIDTH) return width;
  } catch {
    // Resizing still works when browser storage is unavailable.
  }
  return DEFAULT_WIDTH;
}

interface DragStart {
  pointerId: number;
  x: number;
  width: number;
}

interface ArchiveSplitViewProps {
  sidebar: ReactNode;
  children: ReactNode;
}

export function ArchiveSplitView({ sidebar, children }: ArchiveSplitViewProps) {
  const sidebarId = useId();
  const containerRef = useRef<HTMLDivElement>(null);
  const splitterRef = useRef<HTMLDivElement>(null);
  const dragStart = useRef<DragStart | null>(null);
  const [preferredWidth, setPreferredWidth] = useState(readWidth);
  const [dragWidth, setDragWidth] = useState<number | null>(null);
  const [availableWidth, setAvailableWidth] = useState(() => window.innerWidth - 16);

  useEffect(() => {
    const container = containerRef.current!;
    const splitter = splitterRef.current!;
    const observer = new ResizeObserver(() => {
      setAvailableWidth(container.clientWidth - splitter.offsetWidth);
    });
    observer.observe(container);
    observer.observe(splitter);
    return () => observer.disconnect();
  }, []);

  const maxWidth = Math.max(MIN_WIDTH, Math.min(MAX_WIDTH, availableWidth - MIN_DETAIL_WIDTH));
  const clampWidth = (width: number) => Math.min(maxWidth, Math.max(MIN_WIDTH, width));
  // A smaller window clamps the visible width without overwriting the user's preference.
  const width = clampWidth(dragWidth ?? preferredWidth);

  function commitWidth(next: number) {
    setPreferredWidth(next);
    try {
      window.localStorage.setItem(WIDTH_KEY, String(next));
    } catch {
      // The preference remains usable for the current view.
    }
  }

  function handlePointerDown(event: PointerEvent<HTMLDivElement>) {
    if (!event.isPrimary || event.button !== 0 || dragStart.current) return;
    event.preventDefault();
    event.currentTarget.focus();
    event.currentTarget.setPointerCapture(event.pointerId);
    dragStart.current = { pointerId: event.pointerId, x: event.clientX, width };
  }

  function getDragWidth(event: PointerEvent<HTMLDivElement>, start: DragStart) {
    return clampWidth(Math.round(start.width + event.clientX - start.x));
  }

  function handlePointerMove(event: PointerEvent<HTMLDivElement>) {
    const start = dragStart.current;
    if (start?.pointerId === event.pointerId) setDragWidth(getDragWidth(event, start));
  }

  function cancelDrag(event: PointerEvent<HTMLDivElement>) {
    if (dragStart.current?.pointerId !== event.pointerId) return;
    dragStart.current = null;
    setDragWidth(null);
  }

  function handlePointerUp(event: PointerEvent<HTMLDivElement>) {
    const start = dragStart.current;
    if (start?.pointerId !== event.pointerId) return;
    const next = getDragWidth(event, start);
    cancelDrag(event);
    if (next !== start.width) commitWidth(next);
  }

  function handleKeyDown(event: KeyboardEvent<HTMLDivElement>) {
    let next: number;
    switch (event.key) {
      case 'ArrowLeft': next = clampWidth(width - KEYBOARD_STEP); break;
      case 'ArrowRight': next = clampWidth(width + KEYBOARD_STEP); break;
      case 'Home': next = MIN_WIDTH; break;
      case 'End': next = maxWidth; break;
      default: return;
    }
    event.preventDefault();
    if (next !== width) commitWidth(next);
  }

  return (
    <div className={styles.body} ref={containerRef}>
      <aside
        id={sidebarId}
        aria-label="Ordnerbaum"
        className={styles.sidebar}
        style={{ '--archive-sidebar-width': `${width}px` } as CSSProperties}
      >
        {sidebar}
      </aside>
      <div
        ref={splitterRef}
        className={styles.splitter}
        role="separator"
        tabIndex={0}
        aria-label="Breite des Ordnerbaums"
        aria-controls={sidebarId}
        aria-orientation="vertical"
        aria-valuemin={MIN_WIDTH}
        aria-valuemax={maxWidth}
        aria-valuenow={width}
        aria-valuetext={`${width} Pixel`}
        title="Ziehen oder Pfeiltasten verwenden. Doppelklick setzt die Breite zurück."
        onPointerDown={handlePointerDown}
        onPointerMove={handlePointerMove}
        onPointerUp={handlePointerUp}
        onPointerCancel={cancelDrag}
        onLostPointerCapture={cancelDrag}
        onKeyDown={handleKeyDown}
        onDoubleClick={() => commitWidth(DEFAULT_WIDTH)}
      />
      <main className={styles.main}>{children}</main>
    </div>
  );
}
