// Umfang eines verify.js-Laufs: Backend nur prüfen, wenn sich Backend-Dateien seit dem letzten grünen Lauf geändert haben.
// "Backend" ist alles außer web/, docs/ und Markdown. Der Fingerabdruck hasht nur diese Dateien (Inhalt, nicht HEAD),
// ein Commit des geprüften Stands hält ihn also gültig.
// Backend also includes the files under web/ or docs/ that a backend check reads (BACKEND_READS_FRONTEND), and the
// hash covers the file mode. The CI uses treeFingerprint of the commit for its backend-green record (backend-green.mjs).

const { execFileSync } = require("child_process");
const crypto = require("crypto");
const fs = require("fs");
const path = require("path");

const RECORD = path.join(".claude", "verify-results", "backend-green.json");

// path -> the backend check that reads it. .NET tests never read web/ (web/tests/backend-contract.test.ts does that).
const BACKEND_READS_FRONTEND = new Map([["docs/api/openapi.json", "openapi:check (CI) and web api:check against the build"]]);

function affectsBackend(rel) {
  const p = rel.replace(/\\/g, "/");
  if (BACKEND_READS_FRONTEND.has(p)) return true;
  return !(p.startsWith("web/") || p.startsWith("docs/") || /\.md$/i.test(p));
}

function git(root, args, input) {
  return execFileSync("git", args, {
    cwd: root,
    input: input == null ? undefined : Buffer.from(input),
    stdio: [input == null ? "ignore" : "pipe", "pipe", "ignore"],
    maxBuffer: Infinity,
  });
}

const zsplit = (buf) => buf.toString("utf8").split("\0").filter(Boolean);

function hashEntries(entries) {
  const h = crypto.createHash("sha1");
  for (const rel of [...entries.keys()].sort()) {
    const { mode, id } = entries.get(rel);
    h.update(`${rel}\0${mode}\0${id}\n`);
  }
  return h.digest("hex");
}

function modeOf(st) {
  return st.mode & 0o100 ? "100755" : "100644";
}

function backendFingerprint(root) {
  try {
    const entries = new Map();
    for (const e of zsplit(git(root, ["ls-files", "-s", "-z"]))) {
      const m = /^(\d+) ([0-9a-f]+) \d\t(.*)$/s.exec(e);
      if (m && affectsBackend(m[3])) entries.set(m[3], { mode: m[1], id: m[2] });
    }
    const changed = [...zsplit(git(root, ["diff", "--name-only", "-z"])), ...zsplit(git(root, ["ls-files", "--others", "--exclude-standard", "-z"]))];
    const toHash = [];
    for (const rel of new Set(changed.filter(affectsBackend))) {
      let st;
      try {
        st = fs.lstatSync(path.join(root, rel));
      } catch {
        entries.delete(rel);
        continue;
      }
      if (st.isFile()) toHash.push({ rel, mode: modeOf(st) });
    }
    if (toHash.some((f) => /[\r\n]/.test(f.rel))) return null;
    if (toHash.length) {
      const ids = git(root, ["hash-object", "--stdin-paths"], toHash.map((f) => f.rel).join("\n") + "\n").toString("utf8").trim().split("\n");
      if (ids.length !== toHash.length) return null;
      toHash.forEach((f, i) => entries.set(f.rel, { mode: f.mode, id: ids[i] }));
    }
    return hashEntries(entries);
  } catch {
    return null;
  }
}

// The committed state only: untracked caches in a CI checkout (.nuget, .npm) never change it.
function treeFingerprint(root, rev = "HEAD") {
  try {
    const entries = new Map();
    for (const e of zsplit(git(root, ["ls-tree", "-r", "-z", rev]))) {
      const m = /^(\d+) \w+ ([0-9a-f]+)\t(.*)$/s.exec(e);
      if (m && affectsBackend(m[3])) entries.set(m[3], { mode: m[1], id: m[2] });
    }
    return hashEntries(entries);
  } catch {
    return null;
  }
}

function readRecord(root) {
  try {
    return JSON.parse(fs.readFileSync(path.join(root, RECORD), "utf8"));
  } catch {
    return null;
  }
}

function writeRecord(root, fp, level) {
  if (!fp) return;
  const file = path.join(root, RECORD);
  fs.mkdirSync(path.dirname(file), { recursive: true });
  fs.writeFileSync(file, JSON.stringify({ fp, level, at: new Date().toISOString() }));
}

// Ein quick-Lauf deckt nur quick ab, ein full-Lauf beides.
function backendCovered(record, fp, level) {
  return !!(record && fp && record.fp === fp && (record.level === "full" || level === "quick"));
}

module.exports = { BACKEND_READS_FRONTEND, affectsBackend, backendFingerprint, treeFingerprint, readRecord, writeRecord, backendCovered };
