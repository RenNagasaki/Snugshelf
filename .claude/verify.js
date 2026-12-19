#!/usr/bin/env node
// .claude/verify.js — das EINE Prüfkommando dieses Projekts.
//
// Aufruf:  node .claude/verify.js      (keine Argumente, aus dem Repo-Wurzelverzeichnis)
//
// Vertrag (global, siehe CLAUDE.md, 'Verify-Konvention'):
//   exit 0        = Build UND Tests grün
//   exit != 0     = kaputt; stdout/stderr enthalten den ersten echten Fehler
//
// Schritte (M0 T4, T5): .NET-Build ohne Warnung (schreibt docs/api/openapi.json neu), dann Web (npm ci bei
// Bedarf, api:check gegen die frische openapi.json, lint, typecheck, test, build nach Server/wwwroot),
// dann alle .NET-Tests inkl. Architektur- und Integrationstests, zuletzt die Playwright-E2E (T14) gegen zwei
// lokal gestartete Server (web/e2e/serve.mjs) auf zwei freien Ports je Lauf. Die E2E braucht einmal `cd web && npx playwright install chromium webkit`,
// auf macOS zusätzlich Google Chrome für den Lauf über die LAN-Adresse (playwright.config.ts).
//
// Postgres für die Integrationstests (D58): SNUGSHELF_TEST_PG (Connection-String, z. B. CI-Service
// oder lokale Instanz), sonst startet Testcontainers postgres:18. Docker braucht es seit T6 immer:
// Die Pooler- und Versionstests starten PgBouncer und postgres:17 per Testcontainers (D59). Ohne
// Docker bricht verify mit exit 3 und klarer Meldung ab, statt Tests still zu überspringen.
//
// Stufen (Verify-Konvention): ohne VERIFY_LEVEL bzw. =full alles. VERIFY_LEVEL=quick (Stop-Hook) prüft Build,
// Web ohne build, Migrationen, tools und alle .NET-Testmodule außer Snugshelf.IntegrationTests (der volle Lauf
// dauert dort ~9 min und braucht Docker), ohne E2E. Before done: quick locally; the full run is the origin/main
// pipeline (ci-verify: full in CLAUDE.md, DEPLOYMENT "Coverage of the full check").
//
// Umfang (2026-11-28, tools/verify/scope.js): Hat ein grüner Lauf derselben oder einer höheren Stufe genau den
// jetzigen Stand aller Backend-Dateien (alles außer web/, docs/ und *.md, aber mit docs/api/openapi.json) gesehen, prüft verify nur das Frontend:
// Web ohne E2E, kein .NET, kein Docker. Ein quick-Lauf deckt nur quick ab, ein full-Lauf beides.
// VERIFY_SCOPE=all erzwingt den ganzen Lauf.

const { spawnSync } = require("child_process");
const fs = require("fs");
const path = require("path");

const root = path.resolve(__dirname, "..");
const web = path.join(root, "web");
const win = process.platform === "win32";
const level = (process.env.VERIFY_LEVEL || "full").toLowerCase();
if (level !== "full" && level !== "quick") {
  console.error(`verify: unbekannte VERIFY_LEVEL '${level}' (erlaubt: full, quick)`);
  process.exit(2);
}
const quick = level === "quick";
const integrationProject = "Snugshelf.IntegrationTests";
const scope = require(path.join(root, "tools", "verify", "scope.js"));
const backendFp = scope.backendFingerprint(root);
const webOnly = process.env.VERIFY_SCOPE !== "all" && scope.backendCovered(scope.readRecord(root), backendFp, level);

// Nur wenn die Backend-Dateien während des Laufs gleich blieben, sonst bürgte die Marke für ungeprüften Code.
function recordBackendGreen() {
  if (backendFp && scope.backendFingerprint(root) === backendFp) scope.writeRecord(root, backendFp, level);
}

// Ein Aufruf. Die Ausgabe geht unverändert durch, damit der erste echte
// Fehler im Klartext sichtbar bleibt statt in einem Puffer zu verschwinden.
function run(cmd, args, cwd = root, quiet = false, env = process.env) {
  // Windows löst npm/npx nur über ihre .cmd-Wrapper auf.
  const bin = win && /^(npm|npx)$/.test(cmd) ? `${cmd}.cmd` : cmd;
  const r = spawnSync(bin, args, { stdio: quiet ? "ignore" : "inherit", cwd, env, shell: win && bin.endsWith(".cmd") });
  if (r.error) {
    if (!quiet) console.error(`verify: '${cmd}' nicht ausführbar — ${r.error.message}`);
    return 127;
  }
  return r.status === null ? 1 : r.status;
}

// Ein Schritt, der grün sein MUSS: beim ersten roten ist Schluss.
function step(label, cmd, args, cwd = root, env = process.env) {
  console.log(`\n== verify: ${label}`);
  const code = run(cmd, args, cwd, false, env);
  if (code !== 0) {
    console.error(`\nverify: ROT bei '${label}' (exit ${code})`);
    process.exit(code);
  }
}

function fail(code, msg) {
  console.error(`verify: ${msg}`);
  process.exit(code);
}

// --- Vorbedingungen --------------------------------------------------------
if (run("dotnet", ["--version"], root, true) !== 0) fail(2, "dotnet nicht gefunden (SDK laut global.json)");
if (run("npm", ["--version"], root, true) !== 0) fail(2, "npm nicht gefunden (Node 24 LTS)");

// Docker-Endpunkt (2026-11-23): ein entfernter Docker-Host per Docker-Context (tcp + mTLS) statt einer lokalen
// VM. Die docker-CLI liest den aktiven Context selbst, Testcontainers nur die Umgebung: Ohne DOCKER_HOST übernimmt
// verify deshalb Endpunkt und TLS-Ordner des aktiven Contexts (für alle Kindprozesse). Ports der Testcontainer
// liegen dann auf dem Docker-Host, Tests nehmen sie nur über Hostname/GetMappedPublicPort.
function useDockerContext() {
  if (process.env.DOCKER_HOST) return;
  const r = spawnSync("docker", ["context", "inspect"], { encoding: "utf8" });
  if (r.status !== 0) return;
  let context;
  try {
    [context] = JSON.parse(r.stdout);
  } catch {
    return;
  }
  const endpoint = context?.Endpoints?.docker;
  if (!endpoint?.Host?.startsWith("tcp://")) return;
  process.env.DOCKER_HOST = endpoint.Host;
  const tls = context.Storage?.TLSPath && path.join(context.Storage.TLSPath, "docker");
  if (tls && fs.existsSync(tls)) {
    process.env.DOCKER_TLS_VERIFY = "1";
    process.env.DOCKER_CERT_PATH = tls;
  }
  console.log(`verify: Docker über Context '${context.Name}' (${endpoint.Host}${tls ? ", TLS" : ""})`);
}
useDockerContext();

if (webOnly) console.log(`verify: Backend unverändert seit dem letzten grünen ${scope.readRecord(root).level}-Lauf, prüfe nur das Frontend (alles: VERIFY_SCOPE=all)`);

if (!quick && !webOnly && run("docker", ["info"], root, true) !== 0) {
  fail(
    3,
    "kein Docker für die Integrationstests (Testcontainers: PgBouncer und postgres:17 für die Startprüfungen, " +
      "ohne SNUGSHELF_TEST_PG auch postgres:18). Docker-Context des Docker-Hosts aktivieren " +
      "('docker context use <name>', DEPLOYMENT „Lokal prüfen“) oder DOCKER_HOST setzen.",
  );
}

// --- .NET-Build (Debug schreibt docs/api/openapi.json, die Web-Typen prüfen dagegen) --------------
if (!webOnly) step("dotnet: build", "dotnet", ["build", "Snugshelf.slnx", "--nologo", "-v", "q"]);

// --- Web -------------------------------------------------------------------
const lock = path.join(web, "package-lock.json");
const installed = path.join(web, "node_modules", ".package-lock.json");
const needsInstall = !fs.existsSync(installed) || fs.statSync(lock).mtimeMs > fs.statSync(installed).mtimeMs;
if (needsInstall) step("web: npm ci", "npm", ["ci", "--no-audit", "--no-fund"], web);
step("web: api:check (sonst: cd web && npm run api:generate)", "npm", ["run", "api:check"], web);
step("web: lint", "npm", ["run", "lint"], web);
step("web: typecheck", "npm", ["run", "typecheck"], web);
// Parallelität begrenzt (2026-11-21, Leistungsnot auf dem MacBook mit 18 Kernen): ungebremst liefen alle
// Testmodule zugleich, jedes mit einem Thread je Kern, dazu Testcontainers. Anheben per Umgebungsvariable.
// MTP statt VSTest, deshalb nicht RunConfiguration.MaxCpuCount.
const testModules = process.env.SNUGSHELF_TEST_MODULES || "2";
const testThreads = process.env.SNUGSHELF_TEST_THREADS || "4";
step("web: test", "npm", ["test", "--", `--maxWorkers=${testThreads}`], web);
if (!quick) step("web: build", "npm", ["run", "build"], web);
if (webOnly) {
  console.log(`\nverify: GRÜN (${level}, nur Frontend: Backend unverändert, ohne .NET und E2E)`);
  process.exit(0);
}

// --- Migrationen: Modell ohne Migration, beide Provider gleich (wie CI-Job migrations:check) ----------
step("migrations: check", "bash", ["tools/check-migrations.sh"]);

// --- tools: Lizenz-Helfer (jellyfin-ffmpeg-Version, Quell-Link, docker-build.sh-Parser; wie CI-Job license:check) ---
step("tools: test", "node", ["--test", "tools/licenses/*.test.mjs", "tools/verify/*.test.mjs"]);

// --- .NET-Tests -------------------------------------------------------------
if (quick) {
  const projects = fs.readdirSync(path.join(root, "tests"))
    .filter((name) => name !== integrationProject && name.endsWith("Tests") && fs.existsSync(path.join(root, "tests", name, `${name}.csproj`)))
    .sort();
  for (const name of projects) {
    step(`dotnet: test ${name} (quick)`, "dotnet", ["test", "--project", path.join("tests", name), "--no-build",
      "--max-threads", testThreads]);
  }
  recordBackendGreen();
  console.log(`\nverify: GRÜN (quick, ohne ${integrationProject} und E2E)`);
  process.exit(0);
}
step("dotnet: test", "dotnet", ["test", "--solution", "Snugshelf.slnx", "--no-build",
  "--max-parallel-test-modules", testModules, "--max-threads", testThreads]);

// --- E2E (Debug-Build und wwwroot von oben) ----------------------------------
// Zwei freie Ports je Lauf (Welle 2.0): verify.js läuft in mehreren Worktrees zugleich, feste Ports kollidierten.
// Das Betriebssystem vergibt sie (Port 0), playwright.config.ts liest sie aus E2E_PREFIX_PORT/E2E_LAN_PORT.
function freePorts(count) {
  const probe =
    "const net=require('net');const s=[];let n=" + count + ";" +
    "for(let i=0;i<n;i++){const v=net.createServer();v.listen(0,'0.0.0.0',()=>{s.push(v);" +
    "if(s.length===n){console.log(s.map(x=>x.address().port).join(' '));s.forEach(x=>x.close());}});}";
  const r = spawnSync(process.execPath, ["-e", probe], { encoding: "utf8" });
  const ports = (r.stdout || "").trim().split(" ").filter(Boolean);
  if (r.status !== 0 || ports.length !== count) fail(1, `keine freien Ports für die E2E (${r.stderr || r.stdout})`);
  return ports;
}
const [prefixPort, lanPort] = freePorts(2);
// Eigenes Ergebnisverzeichnis je Lauf: Zwei Läufe im selben Checkout (auch der Stop-Hook neben einem eigenen) teilten
// sich web/e2e-results, Playwright leert es beim Start und löschte dem anderen die Traces (ENOENT, E2E rot).
// Bei Grün weg, bei Rot bleibt es für den Trace, Reste älter als ein Tag räumt der nächste Lauf.
const results = path.join(web, "e2e-results");
const dayAgo = Date.now() - 24 * 60 * 60 * 1000;
for (const entry of fs.existsSync(results) ? fs.readdirSync(results) : []) {
  const dir = path.join(results, entry);
  if (entry.startsWith("verify-") && fs.statSync(dir).mtimeMs < dayAgo) fs.rmSync(dir, { recursive: true, force: true });
}
const runResults = path.join(results, `verify-${process.pid}-${prefixPort}`);
step(
  `web: e2e auf Port ${prefixPort}/${lanPort} (Playwright; Browser fehlt: cd web && npx playwright install chromium webkit; ` +
    `Ergebnisse in ${path.relative(root, runResults)})`,
  "npx",
  ["playwright", "test"],
  web,
  { ...process.env, E2E_PREFIX_PORT: prefixPort, E2E_LAN_PORT: lanPort, E2E_RESULTS_DIR: runResults },
);
fs.rmSync(runResults, { recursive: true, force: true });

recordBackendGreen();
console.log("\nverify: GRÜN");
