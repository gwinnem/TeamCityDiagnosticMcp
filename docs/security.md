# Security model and threat notes

## Controls (implemented in code)

- **Single TeamCity origin**: `TeamCityUrlPolicy` builds every URL; callers never supply absolute URLs. HTTPS only (loopback http only in DEBUG builds with an explicit switch).
- **Allowlist by canonical ID**: aliases are resolved to buildType IDs through the REST API at startup. Build IDs are authorized by ownership lookup; missing, unauthorized and foreign builds are indistinguishable (`NOT_FOUND`). Responses are revalidated for ownership.
- **Read-only transport**: GET only, path allowlist (`EndpointPolicy`), no redirects, no cookies, bounded (decompressed) bodies, bounded retries with `Retry-After`, concurrency limit.
- **Secrets**: the token comes from `TEAMCITY_TOKEN` only, is sent as a bearer header, and is redacted from every output string together with known secret patterns. Parameter values flagged secret are withheld.
- **Untrusted text**: logs, messages and names from TeamCity are sanitized (ANSI/control characters, malformed UTF-16) and treated as data. The log filter is a literal substring, never a regex.
- **Cursors**: HMAC-signed with a per-process key, bound to configuration, branch, filters, sort and page size, expiring.
- **No** generic HTTP proxy, mutation endpoints, shell execution, artifact download, Git access or global discovery.
- **Fail closed**: any allowlist or credential error aborts startup.

## Residual risks

- Sanitization is heuristic; unknown secret formats can escape.
- The configuration file is protected by the installer (`icacls`); the server itself does not check file ACLs.
- The `/downloadBuildLog.html` endpoint is not part of the documented REST API and must be verified per installation (see `endpoint-mapping.md`).
- Tools return text envelopes, so MCP `isError` is not set for error envelopes.

## Guards

`tests/TeamCityDiagnosticMcp.SecurityTests` contains authorization, endpoint, transport and source-scan tests (no STDOUT writes, no mutating verbs, no redirects/cookies, no TLS bypass, no process execution).
