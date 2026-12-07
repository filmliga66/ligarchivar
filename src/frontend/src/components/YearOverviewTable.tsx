import { useState } from 'react';
import type { OverviewMedium, PhotoOverviewRow, VideoOverviewRow, YearOverview } from '../types/yearOverview';
import styles from './YearOverviewPanel.module.css';

interface Cell {
  text: string;
  number?: number;
  duration?: boolean;
}

type SortColumn = 'club' | 'date';
type SortDirection = 'ascending' | 'descending';

const clubOrder = new Intl.Collator('de');

function formatDuration(seconds: number): string {
  const hours = Math.floor(seconds / 3600).toString().padStart(2, '0');
  const minutes = Math.floor(seconds / 60 % 60).toString().padStart(2, '0');
  const remainder = (seconds % 60).toString().padStart(2, '0');
  return `${hours}:${minutes}:${remainder}`;
}

function formatDate(date: string): string {
  const [year, month, day] = date.split('-');
  if (month !== '00') {
    return day === '00' ? `${month}.${year} (Tag unbekannt)` : `${day}.${month}.${year}`;
  }

  const dayLabel = day === '00' ? '' : `, Tag: ${day}`;
  return `${year} (Monat unbekannt${dayLabel})`;
}

function toCells(row: PhotoOverviewRow | VideoOverviewRow): Cell[] {
  const fields: Cell[] = [{ text: row.club }, { text: formatDate(row.date) }, { text: row.event }];
  if ('imageCount' in row) {
    fields.push({ text: String(row.imageCount), number: row.imageCount });
  } else if (row.durationSeconds === null) {
    const count = row.videoCount === 1 ? 'Laufzeit' : 'Laufzeiten';
    const verb = row.missingDurations === 1 ? 'fehlt' : 'fehlen';
    fields.push({ text: `Unvollständig (${row.missingDurations} von ${row.videoCount} ${count} ${verb})` });
  } else {
    fields.push({ text: formatDuration(row.durationSeconds), number: row.durationSeconds / 86400, duration: true });
  }
  return fields;
}

function escapeHtml(text: string): string {
  return text.replaceAll('&', '&amp;').replaceAll('<', '&lt;').replaceAll('>', '&gt;').replaceAll('"', '&quot;');
}

async function copyForExcel(headers: string[], rows: Cell[][]) {
  const plain = [headers, ...rows.map(row => row.map(cell => cell.text))].map(row => row.join('\t')).join('\r\n');
  const header = `<tr>${headers.map(text => `<th>${escapeHtml(text)}</th>`).join('')}</tr>`;
  const body = rows.map(row => `<tr>${row.map(cell => {
    const number = cell.number === undefined ? '' : ` x:num="${cell.number}"`;
    const format = cell.duration ? ` style='mso-number-format:"\\[h\\]\\:mm\\:ss"'` : '';
    return `<td${number}${format}>${escapeHtml(cell.text)}</td>`;
  }).join('')}</tr>`).join('');
  const html = `<html xmlns:x="urn:schemas-microsoft-com:office:excel"><body><table>${header}${body}</table></body></html>`;

  // The synchronous copy event preserves Excel's HTML metadata and also works on HTTP.
  let copied = false;
  function writeClipboard(event: ClipboardEvent) {
    if (!event.clipboardData) return;
    event.clipboardData.setData('text/html', html);
    event.clipboardData.setData('text/plain', plain);
    event.preventDefault();
    copied = true;
  }
  document.addEventListener('copy', writeClipboard);
  try {
    document.execCommand('copy');
  } finally {
    document.removeEventListener('copy', writeClipboard);
  }
  if (!copied) {
    await navigator.clipboard.write([new ClipboardItem({
      'text/html': new Blob([html], { type: 'text/html' }),
      'text/plain': new Blob([plain], { type: 'text/plain' }),
    })]);
  }
}

export function YearOverviewTable({ medium, overview }: {
  medium: OverviewMedium;
  overview: YearOverview<PhotoOverviewRow | VideoOverviewRow>;
}) {
  const [copyStatus, setCopyStatus] = useState('');
  const [sort, setSort] = useState<{ column: SortColumn; direction: SortDirection }>({
    column: 'date',
    direction: 'ascending',
  });
  const columns: { label: string; sortColumn?: SortColumn }[] = [
    { label: 'Verein', sortColumn: 'club' },
    { label: 'Datum', sortColumn: 'date' },
    { label: 'Event' },
    { label: medium === 'Digitalfoto' ? 'Anzahl Bilder' : 'Summe Videomaterial' },
  ];
  const direction = sort.direction === 'ascending' ? 1 : -1;
  const rows = overview.rows.toSorted((left, right) => {
    const dateOrder = left.date.localeCompare(right.date);
    if (sort.column === 'date') return direction * dateOrder;

    return direction * clubOrder.compare(left.club, right.club) || dateOrder;
  }).map(row => ({
    key: `${row.club}/${row.date}/${row.event}`,
    cells: toCells(row),
  }));

  function changeSort(column: SortColumn) {
    setSort(current => ({
      column,
      direction: current.column === column && current.direction === 'ascending' ? 'descending' : 'ascending',
    }));
  }

  async function handleCopy() {
    try {
      await copyForExcel(columns.map(column => column.label), rows.map(row => row.cells));
      setCopyStatus('Für Excel kopiert.');
    } catch {
      setCopyStatus('Die Übersicht konnte nicht kopiert werden.');
    }
  }

  return (
    <>
      <div className={styles.toolbar}>
        <button className={styles.action} onClick={() => void handleCopy()}>Für Excel kopieren</button>
        <span role="status">{copyStatus}</span>
      </div>
      <p>Ungültige Eventordner ausgelassen: {overview.invalidEvents}</p>
      <div className={styles.tableScroll}>
        <table className={styles.table}>
          <thead>
            <tr>
              {columns.map(({ label, sortColumn }) => {
                const active = sort.column === sortColumn;
                return (
                  <th key={label} scope="col" aria-sort={active ? sort.direction : undefined}>
                    {sortColumn ? (
                      <button type="button" className={styles.sortButton} onClick={() => changeSort(sortColumn)}>
                        {label}
                        {active && <span aria-hidden="true">{sort.direction === 'ascending' ? '↑' : '↓'}</span>}
                      </button>
                    ) : label}
                  </th>
                );
              })}
            </tr>
          </thead>
          <tbody>
            {rows.map(({ key, cells }) => (
              <tr key={key}>
                {cells.map((cell, column) => <td key={columns[column].label}>{cell.text}</td>)}
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      {rows.length === 0 && <p>Keine gültigen Events in diesem Jahr.</p>}
    </>
  );
}
