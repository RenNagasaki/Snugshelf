/** Fehler der API als problem+json mit stabilem code (ARCHITECTURE §7). Die UI übersetzt über den code. */
export interface Problem {
  readonly status: number;
  readonly code: string;
  readonly title?: string;
}

export class ApiError extends Error {
  constructor(readonly problem: Problem) {
    super(`${String(problem.status)} ${problem.code}`);
    this.name = 'ApiError';
  }
}

/** Liest code und title aus einer Fehlerantwort; ohne problem+json bleibt nur der Status. */
export async function readProblem(response: Response): Promise<Problem> {
  try {
    const body: unknown = await response.clone().json();
    if (typeof body === 'object' && body !== null) {
      const record = body as Record<string, unknown>;
      const code = typeof record.code === 'string' ? record.code : fallbackCode(response.status);
      return typeof record.title === 'string'
        ? { status: response.status, code, title: record.title }
        : { status: response.status, code };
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
    if (typeof record.code === 'string') return { status, code: record.code };
  }
  return { status, code: fallbackCode(status) };
}

function fallbackCode(status: number): string {
  if (status === 401) return 'auth.unauthorized';
  if (status === 429) return 'request.rate_limited';
  if (status >= 500) return 'server.internal_error';
  return 'request.invalid';
}
