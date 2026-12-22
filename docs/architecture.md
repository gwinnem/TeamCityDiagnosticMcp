# Architecture

## Projects

| Project | Role |
| --- | --- |
| `TeamCityDiagnosticMcp.Core` | Configuration loader, URL policy (origin lock), allowlist, authorization service, cursor codec, log/result sanitizer, envelopes, shared interfaces |
| `TeamCityDiagnosticMcp.TeamCity` | `TeamCityHttpClient` (hardened transport), `EndpointPolicy` (path allowlist), `TeamCityGateway` (typed read-only gateway), `StartupInitializer` |
| `TeamCityDiagnosticMcp.Diagnostics` | Failure classification, log parser, diagnostics, settings and comparison services |
| `TeamCityDiagnosticMcp.Host` | STDIO host, DI wiring, `ToolExecutor`, the ten MCP tools |

Dependencies point inward: Host -> Diagnostics/TeamCity -> Core.

## Request flow

1. MCP client calls a tool (`TeamCityTools`).
2. `ToolExecutor` applies the operation deadline and a correlation ID.
3. Services call `IBuildAuthorizationService` first. Build IDs are authorized by a minimal ownership lookup and must belong to an allowlisted canonical buildType ID; everything else is the same neutral `NOT_FOUND`.
4. `ITeamCityGateway` issues explicit, locator-built GET requests through `TeamCityHttpClient` (origin lock, no redirects, bounded bodies, retries).
5. Responses are revalidated for ownership, converted to typed records, then serialized into the envelope.
6. `ResultSanitizer` walks every string of the envelope (token, secret patterns, ANSI, control characters) before the size check and return.

## Startup

`StartupInitializer` runs before the host accepts requests: version check, resolution of every configured alias to a canonical ID through the REST API, capability probes, then activation of the allowlist. Any failure aborts startup with exit code 2 and no partial activation.

## STDIO rule

STDOUT carries the MCP protocol only. Logs and startup errors go to STDERR (JSON console logger). `SourceScanTests` fail the build if production code writes to STDOUT.
