# Known limitations and status

## Status

The solution builds in Debug with 0 warnings and 0 errors (22 Dec 2026). All 195 automated tests pass (22 Dec 2026). The server has **not been run against a real TeamCity installation**. No claim of tested or production-ready status is made.

## Known gaps

- MCP SDK 2.4.1 API usage (attribute properties, host wiring) is unverified.
- In-process MCP `initialize` protocol test is not implemented; protocol tests are reflection-based.
- Configuration file ACLs are applied by the installer only (SEC-038).
- VCS root URL and branch specification are not retrieved (generic VCS metadata only).
- Test-history analytics are not implemented.
- Error envelopes are returned as normal tool text, so `isError` is not set.
- Coverage gates (90% line, 85% branch) are not enforced automatically yet and unmeasured.
- Traceability: test display names embed requirement IDs; `build/traceability.ps1` generates the CSV from TRX files. The spec-to-test mapping is partial.
- `/downloadBuildLog.html` and the other endpoints are unverified (`endpoint-mapping.md`).
