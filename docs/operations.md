# Operations

## Build and test (run from the repo root, PowerShell)

```powershell
dotnet build TeamCityDiagnosticMcp.slnx 2>&1 | Tee-Object -FilePath test-build.log
dotnet test TeamCityDiagnosticMcp.slnx 2>&1 | Tee-Object -FilePath test-all.log
```

## Release

```powershell
./build/publish.ps1
./installer/Install.ps1 -PackagePath artifacts/publish/win-x64
```

Publishing to any registry is manual and not part of CI.

## Update and rollback

`Install.ps1` keeps previous versions under `%LOCALAPPDATA%\TeamCityDiagnosticMcp\versions`. Repoint the `current` junction to a previous folder to roll back. `Uninstall.ps1` removes registrations and files but keeps `config.json` unless `-RemoveConfig` is given.

## Logging

JSON logs go to STDERR with correlation IDs. Tokens and secrets are never logged.
