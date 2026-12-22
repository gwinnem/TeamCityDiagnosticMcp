# Troubleshooting

Startup errors are written to STDERR and the process exits with code 2.

| Symptom | Likely cause | Action |
| --- | --- | --- |
| `TEAMCITY_TOKEN ... is not set` | Variable missing in the environment the client starts the server from | Set the user variable and restart the client |
| `UNAUTHENTICATED` | Token rejected | Create a new read-only token |
| `FORBIDDEN` | Token lacks view permissions | Grant view build/config rights on the projects |
| Startup fails on one alias | Configuration ID unknown or not visible | Check the URL and token permissions |
| `NOT_FOUND` for a known build | Build belongs to a configuration outside the allowlist | Add that configuration or use another build |
| `UNSUPPORTED_CAPABILITY` | Older TeamCity or restricted endpoint | See `endpoint-mapping.md` |
| `UPSTREAM_UNAVAILABLE` | TLS, DNS, proxy or 5xx | Check connectivity; redirects are never followed, use the final URL in `ServerUrl` |
| Client shows no tools | Stdout polluted or registration missing | Check the client config entry and stderr output |

Always include the `correlationId` from the envelope when reporting an issue.
