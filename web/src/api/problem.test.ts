import { describe, expect, it } from 'vitest';
import { unwrap } from './client';
import { ApiError, problemExtension, readProblem, toProblem } from './problem';

describe('problem: Erweiterungen von ProblemDetails', () => {
  const body = { type: 'about:blank', title: 'Bad', status: 400, detail: 'x', instance: '/a', traceId: 't', code: 'cleanup.rule.condition_invalid', path: 'children[1].op', libraries: ['Movies'] };

  it('toProblem und readProblem behalten alle Felder außer den Standardfeldern', async () => {
    expect(toProblem(400, body)).toEqual({ status: 400, code: 'cleanup.rule.condition_invalid', extensions: { path: 'children[1].op', libraries: ['Movies'] } });
    expect(await readProblem(Response.json(body, { status: 400 }))).toEqual({
      status: 400,
      code: 'cleanup.rule.condition_invalid',
      title: 'Bad',
      extensions: { path: 'children[1].op', libraries: ['Movies'] },
    });
  });

  it('unwrap wirft ApiError mit Erweiterungen, problemExtension liest sie', () => {
    let thrown: unknown;
    try {
      unwrap({ error: body, response: new Response(null, { status: 400 }) });
    } catch (e) {
      thrown = e;
    }
    expect(thrown).toBeInstanceOf(ApiError);
    expect(problemExtension(thrown, 'path')).toBe('children[1].op');
    expect(problemExtension(thrown, 'detail')).toBeUndefined();
    expect(problemExtension(new Error('x'), 'path')).toBeUndefined();
  });

  it('ohne code: nur der Status-Code, keine Erweiterungen', () => {
    expect(toProblem(429, { path: 'x' })).toEqual({ status: 429, code: 'request.rate_limited' });
    expect(toProblem(500, 'kaputt')).toEqual({ status: 500, code: 'server.internal_error' });
  });
});
