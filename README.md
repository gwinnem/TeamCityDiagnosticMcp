# TeamCity Diagnostic MCP

A local, read-only [Model Context Protocol](https://modelcontextprotocol.io) server that lets an MCP client, such as Claude Code or Claude Desktop, investigate TeamCity builds: what failed, what the log says, and what changed since the last successful run.

It runs on your machine over STDIO, talks to **one** configured TeamCity server, and can only see the build configurations you list. Written in C# on .NET 10. Version 2.0.0.

> [!WARNING]
> **Not yet verified against a real TeamCity installation.** The solution builds cleanly and its 195 automated tests pass (22 Dec 2026), but it should not be considered production-ready. See [Known limitations](docs/known-limitations.md).

## Features

- **Read-only by construction:** GET requests only, against a fixed list of endpoint paths.
- **Allowlist only:** builds outside the configured build configurations are reported as `NOT_FOUND`.
- **Fail closed:** an invalid configuration or credential, or an alias that cannot be resolved, stops startup.
- **Secret handling:** the token is read from an environment variable only and is redacted from output, along with known secret patterns. Redaction is heuristic, so unknown secret formats can slip through.
- **Bounded output:** paging, size limits, timeouts and limited retries.

## Tools

| Tool | What it does |
| --- | --- |
| `teamcity_list_configurations` | Lists the configured aliases and their IDs |
| `teamcity_list_builds` | Lists recent builds, newest first |
| `teamcity_get_latest_build` | Gets the newest build, or the newest completed one |
| `teamcity_get_build` | Gets the details of one build |
| `teamcity_get_build_failures` | Lists failure observations in order, with evidence links |
| `teamcity_get_build_log` | Returns a bounded log excerpt, with an optional text filter |
| `teamcity_get_failed_tests` | Lists failed tests with messages and stack traces |
| `teamcity_get_build_settings` | Shows sanitized effective build settings |
| `teamcity_compare_builds` | Reports observed differences between two builds |
| `teamcity_get_last_successful_build` | Finds the previous successful build on a branch |

Parameters, result envelopes and error codes are described in the [tool reference](docs/tool-reference.md).

## Requirements

- Windows x64
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), to build from source (the published package is self-contained)
- A TeamCity server reachable over HTTPS
- A TeamCity access token with view-only rights on the projects you want to inspect

## Getting started

Run all commands in PowerShell from the repository root.

### 1. Build and install

```powershell
./build/publish.ps1
./installer/Install.ps1
```

The installer verifies checksums, installs for the current user under `%LOCALAPPDATA%\TeamCityDiagnosticMcp`, creates a sample `config.json` if there is none, and registers the server as `teamcity-diagnostic` in Claude Code and Claude Desktop. Existing client configuration files are backed up first. Use `-SkipClaudeCode` or `-SkipClaudeDesktop` to leave one alone, and `-WhatIf` to preview.

### 2. Set the token

```powershell
[Environment]::SetEnvironmentVariable('TEAMCITY_TOKEN', (Read-Host 'TeamCity token'), 'User')
```

Never put the token in a JSON file. The server rejects configuration files that contain credential-like keys.

### 3. Configure

Edit `%LOCALAPPDATA%\TeamCityDiagnosticMcp\config.json`:

```json
{
  "schemaVersion": 1,
  "TeamCity": {
    "ServerUrl": "https://teamcity.example.com",
    "BuildConfigurations": [
      { "Name": "Main build", "Url": "https://teamcity.example.com/buildConfiguration/MyProject_Build" },
      { "Name": "Nightly", "Url": "https://teamcity.example.com/viewType.html?buildTypeId=MyProject_Nightly" }
    ]
  }
}
```

`Name` is the alias you use when asking about a build. `Url` is the address of the build configuration in TeamCity, on the same server as `ServerUrl`. Limits and validation rules are in the [configuration guide](docs/configuration.md).

### 4. Restart your client

Restart the terminal and the MCP client so they pick up the new environment variable. Then try asking:

- "Why did the latest Main build fail?"
- "What changed between the last successful Nightly and the latest one?"
- "Show the log lines containing `error` for that build."

### Manual registration

To use a different MCP client, point it at the executable:

```json
{
  "mcpServers": {
    "teamcity-diagnostic": {
      "command": "C:\\Users\\<you>\\AppData\\Local\\TeamCityDiagnosticMcp\\current\\TeamCityDiagnosticMcp.Host.exe",
      "args": ["--config", "C:\\Users\\<you>\\AppData\\Local\\TeamCityDiagnosticMcp\\config.json"]
    }
  }
}
```

Without `--config`, the server uses the `TEAMCITY_MCP_CONFIG` environment variable, then the default path above.

## Troubleshooting

Startup errors are written to STDERR and the process exits with code 2. The usual causes are a missing `TEAMCITY_TOKEN`, a token without view rights, or a build configuration URL that does not resolve. See [Troubleshooting](docs/troubleshooting.md), and include the `correlationId` from the response when reporting a problem.

## Updating and uninstalling

To update, run the publish and install commands again. To roll back, see [Operations](docs/operations.md).

```powershell
./installer/Uninstall.ps1
```

Your `config.json` is kept unless you add `-RemoveConfig`. The `TEAMCITY_TOKEN` variable is never touched.

## Development

```powershell
dotnet build TeamCityDiagnosticMcp.slnx
dotnet test TeamCityDiagnosticMcp.slnx
```

| Path | Contents |
| --- | --- |
| `src/TeamCityDiagnosticMcp.Core` | Configuration, URL policy, allowlist, authorization, sanitizing |
| `src/TeamCityDiagnosticMcp.TeamCity` | Hardened HTTP client and read-only TeamCity gateway |
| `src/TeamCityDiagnosticMcp.Diagnostics` | Failure classification, log parsing, settings and comparison |
| `src/TeamCityDiagnosticMcp.Host` | STDIO host and MCP tools |
| `tests` | Unit, integration, security and protocol tests |
| `build`, `installer` | Release and per-user install scripts |

STDOUT carries the MCP protocol only; all logging goes to STDERR.

## Documentation

- [Architecture](docs/architecture.md)
- [Configuration](docs/configuration.md)
- [Tool reference](docs/tool-reference.md)
- [Security model](docs/security.md)
- [Endpoint mapping](docs/endpoint-mapping.md)
- [Operations](docs/operations.md)
- [Troubleshooting](docs/troubleshooting.md)
- [Known limitations](docs/known-limitations.md)

## License

[MIT](LICENSE) © 2026 Geirr Winnem
