# CLAUDE.md: DB start in the host (`Snugshelf.Server/Database`, `Startup`, `Cli`)

Moved verbatim from the root `CLAUDE.md` (2026-11-30, baseline rollout).

- Host: `Database/DatabaseProviders` (the only provider choice, DI), `Database/DatabaseStartup` (steps 4 to 6 and 8 for host and CLI, exit codes 65/69/70/75/78), `Startup/InstanceLockMonitor` (30 s, exit code via `ProcessExitCode`), `Cli/DbCommand` (`db upgrade`, `CliDatabase` for later DB commands).
