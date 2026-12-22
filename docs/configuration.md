# Configuration

Default location: `%LOCALAPPDATA%\TeamCityDiagnosticMcp\config.json`. Override with `--config <path>` or the `TEAMCITY_MCP_CONFIG` environment variable.

```json
{
  "schemaVersion": 1,
  "TeamCity": {
    "ServerUrl": "https://teamcity.example.com",
    "BuildConfigurations": [
      { "Name": "Main build", "Url": "https://teamcity.example.com/buildConfiguration/MyProject_Build" }
    ]
  },
  "Limits": { "PageSize": 20, "MaxLogLines": 200 }
}
```

## Rules

- `schemaVersion` must be `1`. Unknown keys, duplicate keys and credential-like keys (token, password, secret ...) are rejected.
- `ServerUrl`: HTTPS only, optional base path, no user info, query, fragment or encoded characters.
- Each `Url` must use the same origin and look like `<server>/buildConfiguration/<id>` or `<server>/viewType.html?buildTypeId=<id>`. The ID is verified through the REST API at startup.
- Names are caller-facing aliases (unique, case-insensitive). Two entries resolving to the same canonical ID are rejected.
- The token is read **only** from the `TEAMCITY_TOKEN` environment variable. Use a read-only token.

## Limits (all optional; values may only be lowered)

| Key | Default | Hard maximum |
| --- | --- | --- |
| PageSize | 20 | 100 |
| MaxLogLines | 500 | 500 |
| MaxResponseBytes | 262144 | 262144 |
| MaxUpstreamBodyBytes | 8388608 | 8388608 |
| HttpTimeoutSeconds | 30 | 60 |
| MaxRetries | 2 | 2 |
| MaxConcurrentRequests | 4 | 8 |
| OperationTimeoutSeconds | 120 | 120 |
| MaxCursorAgeMinutes | 15 | 15 |
| MaxDiagnosticHistoryBuilds | 20 | 100 |
