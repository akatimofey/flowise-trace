# Security policy

## Supported versions

| Version | Supported |
|---|---|
| 0.1.x | Yes |

Security fixes are released for the latest version only.

## Reporting a vulnerability

Please report vulnerabilities privately through GitHub:
**Security → Report a vulnerability** in this repository
([direct link](https://github.com/akatimofey/flowise-trace/security/advisories/new)).

Do not open a public issue, discussion or pull request for a suspected vulnerability.

Include the Flowise Trace version, your Windows version, the steps to reproduce and the impact you expect.
Reports are reviewed by the maintainer on a best-effort basis.

## Protect your data when reporting

- Never include API keys, access tokens, passwords, cookies or other credentials.
- Never attach real execution logs, customer data, prompts or internal URLs.
- Use sanitized or synthetic data, for example `https://flowise.example.com` and made-up IDs.
- If a credential may have been exposed, revoke it in Flowise before you report.

## Scope

Flowise Trace runs locally and talks only to the Flowise Base URL you configure. Issues in Flowise itself should be
reported to the Flowise project.
