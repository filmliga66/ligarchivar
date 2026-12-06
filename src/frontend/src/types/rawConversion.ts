export interface RawConversionCandidate {
  sourceName: string;
  targetName: string;
  exclusionReason: string | null;
  removeOriginal: boolean;
}

export interface RawConversionPreview {
  eventPath: string;
  confirmationToken: string;
  candidates: RawConversionCandidate[];
}

export interface RawConversionFile {
  sourceName: string;
  targetName: string;
  state: 'pending' | 'verified' | 'created' | 'skipped' | 'failed' | 'interrupted';
  sourceStatus: 'retained' | 'removing' | 'removed' | 'unknown';
  reason: string | null;
  verification?: 'complete' | 'samples' | null;
}

export interface RawConversionJob {
  id: string;
  eventPath: string;
  converterVersion: string;
  state: 'running' | 'completed' | 'cancelled' | 'interrupted';
  files: RawConversionFile[];
  message: string | null;
}
