export type OverviewMedium = 'Digitalfoto' | 'Video';

export interface OverviewSelection {
  path: string;
  year: string;
  medium: OverviewMedium;
}

interface OverviewRow {
  club: string;
  date: string; // Archive date (YYYY-MM-DD, with 00 for an unknown month)
  event: string;
}

export interface PhotoOverviewRow extends OverviewRow {
  imageCount: number;
}

export interface VideoOverviewRow extends OverviewRow {
  durationSeconds: number | null;
  videoCount: number;
  missingDurations: number;
}

export interface YearOverview<TRow> {
  rows: TRow[];
  invalidEvents: number;
}

export type VideoOverviewStatus =
  | { state: 'scanning' | 'cancelled' }
  | { state: 'failed'; message: string; detail?: string | null }
  | ({ checkedFiles: number; totalFiles: number } & (
    { state: 'probing' } | { state: 'completed'; overview: YearOverview<VideoOverviewRow> }
  ));
