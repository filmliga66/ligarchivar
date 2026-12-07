export type AuditMode = 'sequential' | 'date' | 'raw' | 'folder';
export type AuditAction = 'rename' | 'delete' | 'raw-verified' | 'raw-samples-verified' | 'raw-created' | 'raw-retained'
  | 'raw-removal-pending' | 'raw-removed' | 'raw-skipped' | 'raw-failed' | 'raw-interrupted';

export interface AuditOperationDto {
  operationId: string;
  startedUtc: string;
  account: string;
  renameMode: AuditMode;
  entryCount: number;
}

export interface AuditPageDto {
  operations: AuditOperationDto[];
  nextBefore: number | null;
}

export interface AuditEntryDto {
  operationId: string;
  timestampUtc: string;
  account: string;
  renameMode: AuditMode;
  action: AuditAction;
  sourcePath: string;
  destinationPath: string | null;
}
