# Contributing to Flowise Trace

Thank you for your interest in improving Flowise Trace. Bug reports, focused fixes and small improvements are welcome.

## Getting started

Requirements: Windows 10/11 x64, .NET SDK 10.0.404 or a later 10.0 feature band (see `global.json`), PowerShell 7.

```powershell
git clone https://github.com/akatimofey/flowise-trace.git
cd flowise-trace
dotnet build FlowiseTrace.sln
dotnet run --project tests/FlowiseTrace.Tests
```

The tests run offline against an in-memory fake Flowise. They never contact a real server.

To build the release executable locally:

```powershell
pwsh -File scripts/build-release.ps1
```

## Pull requests

- Open an issue first for larger changes, so the scope can be agreed on before you start.
- Keep changes minimal and focused on one topic. Follow the existing code style (`.editorconfig`).
- Add or update tests for every behavior change. All tests must pass and the build must have no warnings.
- Describe what changed and how you tested it.
- Do not add telemetry, background network activity, automatic update checks or new runtime dependencies without
  prior discussion.

## Data and confidentiality

- Never commit real execution logs, customer data, prompts, internal URLs, agentflow or execution IDs from a real
  Flowise instance, API keys, access tokens or other credentials.
- Do not submit material that belongs to your employer or a customer.
- Test fixtures must be synthetic or fully sanitized. Use hosts such as `flowise.example.com` or `*.test`.
- Screenshots must show synthetic data only.

## License

By contributing, you agree that your contributions are licensed under the [MIT License](LICENSE).
