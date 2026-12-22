// Mirrors C# DTOs from FL.LigArchivar.Api/Models/Dtos.cs

export type NodeType = 'asset' | 'year' | 'club' | 'event' | 'invalid' | 'ignored';

export type ContentCheckStatus = 'pending' | 'checking' | 'checked' | 'unchecked';

export interface TreeNodeDto {
  name: string;
  path: string;
  isValid: boolean;
  nodeType: NodeType;
  children: TreeNodeDto[] | null;
  contentCheckStatus?: ContentCheckStatus;
  contentProblemCount?: number;
  uncheckedEventCount?: number;
  pendingEventCount?: number;
  checkingEventCount?: number;
}

export interface EventProblemSummaryDto {
  totalGroups: number;
  problemEntryCount: number;
  invalidNameCount: number;
  orphanedDngCount: number;
  unassignedXmpCount: number;
}

export interface FileGroupDto {
  name: string;
  extensions: string[];
  properties: string[];
  isValid: boolean;
  isOrphaned: boolean;
  lastWriteTimeUtc: string | null; // ISO 8601 string from JSON
  sidecars: XmpSidecarDto[];
  xmpUnassignedReason: 'NoMatchingMedia' | 'Ambiguous' | null;
  problemReasons?: string[];
}

export interface XmpSidecarDto {
  name: string;
  isValid: boolean;
  referenceKind: 'FileName' | 'GroupName' | 'VariantStem';
}

export interface EventDetailDto {
  name: string;
  path: string;
  filePrefix: string;
  isValid: boolean;
  isInPictures: boolean;
  files: FileGroupDto[];
  renameStartRange: { min: number; max: number } | null;
  rename?: RenameSummaryDto;
  problemSummary?: EventProblemSummaryDto;
}

export interface RenameSummaryDto {
  operationId: string | null;
  renamed: number;
  deleted: number;
  missingAuditEntries: number;
}

export interface RenameRequestDto {
  startNumber: number;
  fileOrder?: string[];
  confirmationToken?: string;
}

export interface RenamePreviewDto {
  filesToDelete: string[];
  confirmationToken: string;
}

export type RenameResult = EventDetailDto | RenamePreviewDto;

export interface LoginRequestDto {
  username: string;
  password: string;
}

export interface AuthStatusDto {
  authenticated: boolean;
}
