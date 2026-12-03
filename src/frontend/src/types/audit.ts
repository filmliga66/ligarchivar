export type RenameMode = 'sequential' | 'date';

export interface AuditOperationDto {
  operationId: string;
  startedUtc: string;
  account: string;
  renameMode: RenameMode;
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
  renameMode: RenameMode;
  action: 'rename' | 'delete';
  sourcePath: string;
  destinationPath: string | null;
}
