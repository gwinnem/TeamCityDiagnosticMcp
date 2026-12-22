# Endpoint mapping and TeamCity verification

The mapping below is **unverified** against a real TeamCity installation. Verify it before release (specification section 20) and record the result here.

| Purpose | Request | Verified |
| --- | --- | --- |
| Server version | `GET /app/rest/server` | no |
| Verify buildType | `GET /app/rest/buildTypes/id:<id>` | no |
| Ownership lookup | `GET /app/rest/builds/id:<n>?fields=...` | no |
| Build list | `GET /app/rest/builds?locator=buildType:(id:<id>),...` | no |
| Build details | `GET /app/rest/builds/id:<n>` | no |
| Problems | `GET /app/rest/problemOccurrences?locator=build:(id:<n>)` | no |
| Failed tests | `GET /app/rest/testOccurrences?locator=build:(id:<n>),status:FAILURE` | no |
| Compatible agents | `GET /app/rest/agents?locator=compatible:(buildType:(id:<id>))` | no |
| Build log | `GET /downloadBuildLog.html?buildId=<n>` | no |

Locator rules: explicit `state`, `personal:false`, `canceled`, `failedToStart`, `defaultFilter:false`, branch as `(default:true)`, `(default:any)` or `(name:<x>)`. Pagination uses `count`/`start` only; `nextHref` is never followed.

## Verification procedure

1. Run the server against a test configuration and call `teamcity_list_configurations`, `teamcity_get_latest_build` and `teamcity_get_build_log`.
2. Note the TeamCity version reported at startup (stderr) and fill in the table above.
3. If the log endpoint differs, adjust `EndpointPolicy.BuildLog` and the gateway together.
