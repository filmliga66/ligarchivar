import type {
  AuthStatusDto,
  EventDetailDto,
  LoginRequestDto,
  RenameRequestDto,
  RenameResult,
  RenameSummaryDto,
  TreeNodeDto,
} from '../types/archive';
import type { AuditEntryDto, AuditPageDto } from '../types/audit';
import type { RawConversionJob, RawConversionPreview } from '../types/rawConversion';
import type { PhotoOverviewRow, VideoOverviewStatus, YearOverview } from '../types/yearOverview';

// ── Error types ────────────────────────────────────────────────────────────────

export class ApiError extends Error {
  readonly status: number;
  readonly rename?: RenameSummaryDto;
  constructor(status: number, message: string, rename?: RenameSummaryDto) {
    super(message);
    this.status = status;
    this.rename = rename;
    this.name = 'ApiError';
  }
}

export class ConflictError extends ApiError {
  constructor(message: string) {
    super(409, message);
    this.name = 'ConflictError';
  }
}

export class UnauthorizedError extends ApiError {
  constructor() {
    super(401, 'Unauthorized');
    this.name = 'UnauthorizedError';
  }
}

// ── Fetch helper ──────────────────────────────────────────────────────────────

interface ApiErrorBody {
  message?: string;
  title?: string;
  detail?: string;
  errors?: Record<string, string[]>;
  rename?: RenameSummaryDto;
}

async function readApiError(response: Response): Promise<ApiErrorBody> {
  const text = (await response.text().catch(() => '')).trim();
  if (!text || response.headers.get('content-type')?.includes('text/html')) {
    return {};
  }

  let body: unknown;
  try {
    body = JSON.parse(text);
  } catch {
    body = text;
  }

  if (typeof body === 'string') {
    return response.status >= 500 ? {} : { message: body };
  }
  return body !== null && typeof body === 'object' ? body as ApiErrorBody : {};
}

async function apiFetch<T>(
  path: string,
  options?: RequestInit,
): Promise<T> {
  const res = await fetch(path, {
    credentials: 'same-origin',
    headers: {
      'Content-Type': 'application/json',
      ...options?.headers,
    },
    ...options,
  });

  if (res.status === 401) {
    throw new UnauthorizedError();
  }

  if (!res.ok) {
    const body = await readApiError(res);
    const validationErrors = Object.entries(body.errors ?? {}).flatMap(([field, messages]) =>
      Array.isArray(messages) ? messages.map(message => field ? `${field}: ${message}` : message) : []);
    const message = [body.message || body.title, body.detail, ...validationErrors].filter(Boolean).join('\n');

    if (res.status === 409) {
      throw new ConflictError(message || 'A rename operation is already in progress.');
    }
    throw new ApiError(res.status, message || `Request failed with status ${res.status}`, body.rename);
  }

  // 204 No Content, or 200 with an empty body (e.g. login/logout returning Ok())
  if (res.status === 204) {
    return undefined as unknown as T;
  }

  const contentType = res.headers.get('content-type');
  const contentLength = res.headers.get('content-length');
  const hasBody =
    contentLength !== '0' &&
    contentType !== null &&
    contentType.includes('application/json');

  if (!hasBody) {
    return undefined as unknown as T;
  }

  return res.json() as Promise<T>;
}

// ── Auth ──────────────────────────────────────────────────────────────────────

export async function getAuthStatus(): Promise<AuthStatusDto> {
  return apiFetch<AuthStatusDto>('/api/auth/status');
}

export async function login(credentials: LoginRequestDto): Promise<void> {
  await apiFetch<void>('/api/auth/login', {
    method: 'POST',
    body: JSON.stringify(credentials),
  });
}

export async function logout(): Promise<void> {
  await apiFetch<void>('/api/auth/logout', { method: 'POST' });
}

// ── Archive tree ──────────────────────────────────────────────────────────────

export function getTree(options: { path?: string; includeContent?: boolean; signal?: AbortSignal } = {}): Promise<TreeNodeDto[]> {
  const query = new URLSearchParams();
  if (options.path) query.set('path', options.path);
  if (options.includeContent === false) query.set('includeContent', 'false');
  const url = query.size ? `/api/archive/tree?${query}` : '/api/archive/tree';
  return apiFetch<TreeNodeDto[]>(url, { signal: options.signal });
}

// ── Events ────────────────────────────────────────────────────────────────────

export async function getEvent(path: string, signal?: AbortSignal): Promise<EventDetailDto> {
  return apiFetch<EventDetailDto>(`/api/events?path=${encodeURIComponent(path)}`, { signal });
}

export function renameEventFolder(path: string, newName: string): Promise<{ path: string }> {
  return apiFetch(`/api/events/rename-folder?${new URLSearchParams({ path })}`, {
    method: 'POST',
    body: JSON.stringify({ newName }),
  });
}

export function getRawPreview(path: string): Promise<RawConversionPreview> {
  return apiFetch(`/api/events/raw/preview?${new URLSearchParams({ path })}`);
}

export async function getRawJob(path: string, signal?: AbortSignal, id?: string): Promise<RawConversionJob | null> {
  const query = new URLSearchParams({ path });
  if (id) query.set('id', id);
  try {
    return await apiFetch(`/api/events/raw?${query}`, { signal });
  } catch (error) {
    if (error instanceof ApiError && error.status === 404) return null;
    throw error;
  }
}

export function startRawConversion(path: string, confirmationToken: string): Promise<RawConversionJob> {
  return apiFetch(`/api/events/raw?${new URLSearchParams({ path })}`, {
    method: 'POST',
    body: JSON.stringify({ confirmationToken }),
  });
}

export function cancelRawConversion(path: string, id: string): Promise<void> {
  return apiFetch(`/api/events/raw?${new URLSearchParams({ path, id })}`, { method: 'DELETE' });
}

export async function renameEvent(
  path: string,
  request: RenameRequestDto,
): Promise<RenameResult> {
  return apiFetch<RenameResult>(
    `/api/events/rename?path=${encodeURIComponent(path)}`,
    {
      method: 'POST',
      body: JSON.stringify(request),
    },
  );
}

export async function renameEventByDateTime(path: string, confirmationToken?: string): Promise<RenameResult> {
  return apiFetch<RenameResult>(
    `/api/events/rename-by-datetime?path=${encodeURIComponent(path)}`,
    { method: 'POST', body: JSON.stringify({ confirmationToken }) },
  );
}

export function getAuditPage(before: number | null): Promise<AuditPageDto> {
  return apiFetch<AuditPageDto>(before === null ? '/api/audit' : `/api/audit?before=${before}`);
}

export function getAuditOperation(operationId: string): Promise<AuditEntryDto[]> {
  return apiFetch<AuditEntryDto[]>(`/api/audit/${encodeURIComponent(operationId)}`);
}

const yearOverviewPath = '/api/archive/year-overview';

export function getPhotoOverview(year: string, signal: AbortSignal): Promise<YearOverview<PhotoOverviewRow>> {
  return apiFetch(`${yearOverviewPath}/photos?year=${encodeURIComponent(year)}`, { signal });
}

export function startVideoOverview(year: string, jobId: string, signal: AbortSignal): Promise<{ id: string }> {
  return apiFetch(`${yearOverviewPath}/video`, {
    method: 'POST',
    body: JSON.stringify({ year, jobId }),
    signal,
  });
}

export function getVideoOverview(jobId: string, signal: AbortSignal): Promise<VideoOverviewStatus> {
  return apiFetch(`${yearOverviewPath}/video/${jobId}`, { signal });
}

export function cancelVideoOverview(jobId: string): Promise<void> {
  return apiFetch(`${yearOverviewPath}/video/${jobId}`, {
    method: 'DELETE',
    keepalive: true,
    signal: AbortSignal.timeout(5000),
  });
}
