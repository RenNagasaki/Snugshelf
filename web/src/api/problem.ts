/** Fehler der API als problem+json mit stabilem code (ARCHITECTURE §7). Die UI übersetzt über den code. */
export interface Problem {
  readonly status: number;
  readonly code: string;
  readonly title?: string;
  /** Localized explanation of the server (ProblemDetails `detail`), e.g. the reason of `addon.package_invalid`. */
  readonly detail?: string;
  /** Erweiterungen von ProblemDetails (z. B. `path`, `libraries`): alle Felder außer den Standardfeldern. */
  readonly extensions?: Readonly<Record<string, unknown>>;
}

const standardFields: ReadonlySet<string> = new Set(['type', 'title', 'status', 'detail', 'instance', 'code', 'traceId']);

function extensionsOf(record: Record<string, unknown>): Record<string, unknown> {
  return Object.fromEntries(Object.entries(record).filter(([key]) => !standardFields.has(key)));
}

function withDetail(problem: Problem, record: Record<string, unknown>): Problem {
  return typeof record.detail === 'string' ? { ...problem, detail: record.detail } : problem;
}

/** The server `detail` of an API error, else `undefined` (also for other errors). */
export function problemDetail(error: unknown): string | undefined {
  return error instanceof ApiError ? error.problem.detail : undefined;
}

/** Erweiterung `key` eines API-Fehlers, sonst `undefined` (auch bei anderen Fehlern). */
export function problemExtension(error: unknown, key: string): unknown {
  return error instanceof ApiError ? error.problem.extensions?.[key] : undefined;
}

export class ApiError extends Error {
  constructor(readonly problem: Problem) {
    super(`${String(problem.status)} ${problem.code}`);
    this.name = 'ApiError';
  }
}

/** Whether an operation of an addon says that its addon is not loaded on this server (disabled, missing or failed to load). */
export function isAddonOff(error: unknown): boolean {
  return error instanceof ApiError && error.problem.code === 'addon.not_found';
}

/** Liest code, title, detail und Erweiterungen aus einer Fehlerantwort; ohne problem+json bleibt nur der Status. */
export async function readProblem(response: Response): Promise<Problem> {
  try {
    const body: unknown = await response.clone().json();
    if (typeof body === 'object' && body !== null) {
      const record = body as Record<string, unknown>;
      const code = typeof record.code === 'string' ? record.code : fallbackCode(response.status);
      const extensions = extensionsOf(record);
      const problem: Problem =
        typeof record.title === 'string' ? { status: response.status, code, title: record.title, extensions } : { status: response.status, code, extensions };
      return withDetail(problem, record);
    }
  } catch {
    // kein JSON
  }
  return { status: response.status, code: fallbackCode(response.status) };
}

/** Problem aus dem error-Feld von openapi-fetch (dort steht schon das geparste JSON). */
export function toProblem(status: number, error: unknown): Problem {
  if (typeof error === 'object' && error !== null) {
    const record = error as Record<string, unknown>;
    if (typeof record.code === 'string') return withDetail({ status, code: record.code, extensions: extensionsOf(record) }, record);
  }
  return { status, code: fallbackCode(status) };
}

function fallbackCode(status: number): string {
  if (status === 401) return 'auth.unauthorized';
  if (status === 429) return 'request.rate_limited';
  if (status >= 500) return 'server.internal_error';
  return 'request.invalid';
}
