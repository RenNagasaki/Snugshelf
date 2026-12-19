// Fed through stdin into the Playwright image of job e2e, which only receives web/:
// no dependencies and Node 20 APIs only.
import { existsSync, lstatSync, readdirSync, rmSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';

export const DROPPED_LIST = 'dropped-traces.txt';
const TRACE = 'trace.zip';

function listFiles(dir) {
  const files = [];
  const walk = (abs, rel) => {
    for (const entry of readdirSync(abs, { withFileTypes: true })) {
      const childAbs = join(abs, entry.name);
      const childRel = rel === '' ? entry.name : `${rel}/${entry.name}`;
      if (entry.isDirectory()) walk(childAbs, childRel);
      else if (entry.isFile()) files.push({ abs: childAbs, path: childRel, bytes: lstatSync(childAbs).size, trace: entry.name === TRACE });
    }
  };
  walk(dir, '');
  return files;
}

export function trimResults(dir, budgetBytes) {
  if (!existsSync(dir) || !lstatSync(dir).isDirectory()) return { totalBefore: 0, totalAfter: 0, dropped: [] };
  const files = listFiles(dir);
  const totalBefore = files.reduce((sum, f) => sum + f.bytes, 0);
  const traces = files
    .filter((f) => f.trace)
    .sort((a, b) => b.bytes - a.bytes || (a.path < b.path ? -1 : a.path > b.path ? 1 : 0));
  let total = totalBefore;
  const dropped = [];
  for (const trace of traces) {
    if (total <= budgetBytes) break;
    rmSync(trace.abs, { force: true });
    total -= trace.bytes;
    dropped.push({ path: trace.path, bytes: trace.bytes });
  }
  if (dropped.length > 0) {
    writeFileSync(join(dir, DROPPED_LIST), dropped.map((d) => `${d.path}\t${d.bytes}\n`).join(''));
  }
  return { totalBefore, totalAfter: total, dropped };
}

export function main(args, io = { out: (s) => process.stdout.write(s), err: (s) => process.stderr.write(s) }) {
  if (args.length !== 2 || !/^\d+$/.test(args[1])) {
    io.err('usage: e2e-artifacts.mjs <results dir> <budget bytes>\n');
    return 2;
  }
  const budget = Number(args[1]);
  const { totalBefore, totalAfter, dropped } = trimResults(args[0], budget);
  io.out(`e2e artifacts: ${totalBefore} -> ${totalAfter} bytes, dropped ${dropped.length} traces\n`);
  if (totalAfter > budget) {
    io.out(`e2e artifacts: files other than traces alone exceed the budget of ${budget} bytes, nothing left to drop\n`);
  }
  return 0;
}

const isStdin = process.argv[1] === '-';
if (isStdin || (process.argv[1] && fileURLToPath(import.meta.url) === process.argv[1])) {
  process.exitCode = main(process.argv.slice(2));
}
