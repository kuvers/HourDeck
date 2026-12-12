# Security Policy

## Supported Versions
Only the latest release of **HourDeck** (by **Kuvers**) receives security fixes.

## Reporting a Vulnerability
If you discover a security issue (for example, token exposure, DPAPI handling flaw, XML/VDF parser issue, or process-handling bug):
1. **Do not** open a public issue with exploit details or personal tokens.
2. Report it privately via GitHub Security Advisories (Private Vulnerability Reporting) on the repository, or contact **Kuvers** directly through the official repository contact channel.
3. Include steps to reproduce, affected files, and potential impact.

## Local Data Handling
- Refresh tokens are encrypted with Windows DPAPI (`DataProtectionScope.CurrentUser` + application entropy) in `%AppData%\PureIdle\config.json`.
- Crash logs in `%AppData%\PureIdle\error.log` automatically redact JWTs and sensitive tokens.
