# TeamCity Diagnostic MCP - working rules

- Repo root: `C:\gwinnem\teamcity-mcp`. The owner always runs commands from the repo root in PowerShell; give root-runnable commands (`dotnet test tests/<project>`), chained with `;`, never `&&`.
- Test output: run test commands as `<command> 2>&1 | Tee-Object -FilePath test-<name>.log` and read the whole log instead of asking for a paste; use a different log name per run; move a log to `_cleanup/` after reading it. `*.log` is git-ignored.
- Never run unit, e2e or mutation tests as the assistant; the owner runs them. Only ask for a test run when an epic/feature is complete.
- Every code file, type, method and field needs XML documentation comments.
- Commit messages are short; never add Claude attribution, co-author trailers or session links.
- Publishing is manual; never add publish, minify or obfuscate steps to CI.
- Parallel test runners: at most 4 workers.
- Spec: `docs/` and the v2.0 specification are normative; the server is read-only, allowlist-only, fail-closed.
