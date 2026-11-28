// Umfang eines verify.js-Laufs: Backend nur prüfen, wenn sich Backend-Dateien seit dem letzten grünen Lauf geändert haben.
// "Backend" ist alles außer web/, docs/ und Markdown. Der Fingerabdruck hasht nur diese Dateien (Inhalt, nicht HEAD),
// ein Commit des geprüften Stands hält ihn also gültig.

const { execFileSync } = require("child_process");
const crypto = require("crypto");
const fs = require("fs");
const path = require("path");

const RECORD = path.join(".claude", "verify-results", "backend-green.json");

function affectsBackend(rel) {
  const p = rel.replace(/\\/g, "/");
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

function backendFingerprint(root) {
  try {
    const blobs = new Map();
    for (const e of zsplit(git(root, ["ls-files", "-s", "-z"]))) {
      const m = /^\d+ ([0-9a-f]+) \d\t(.*)$/s.exec(e);
      if (m && affectsBackend(m[2])) blobs.set(m[2], m[1]);
    }
    const changed = [...zsplit(git(root, ["diff", "--name-only", "-z"])), ...zsplit(git(root, ["ls-files", "--others", "--exclude-standard", "-z"]))];
    const toHash = [];
    for (const rel of new Set(changed.filter(affectsBackend))) {
      let st;
      try {
        st = fs.lstatSync(path.join(root, rel));
      } catch {
        blobs.delete(rel);
        continue;
      }
      if (st.isFile()) toHash.push(rel);
    }
    if (toHash.some((f) => /[\r\n]/.test(f))) return null;
    if (toHash.length) {
      const ids = git(root, ["hash-object", "--stdin-paths"], toHash.join("\n") + "\n").toString("utf8").trim().split("\n");
      if (ids.length !== toHash.length) return null;
      toHash.forEach((f, i) => blobs.set(f, ids[i]));
    }
    const h = crypto.createHash("sha1");
    for (const rel of [...blobs.keys()].sort()) h.update(`${rel}\0${blobs.get(rel)}\n`);
    return h.digest("hex");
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

module.exports = { affectsBackend, backendFingerprint, readRecord, writeRecord, backendCovered };
