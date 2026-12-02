<p align="center">
  <img src="assets/branding/flowise-trace-icon.png" width="96" height="96" alt="Flowise Trace icon">
</p>

<h1 align="center">Flowise Trace</h1>

<p align="center"><strong>Copy. Export. Investigate.</strong></p>

<p align="center">
  <a href="https://github.com/akatimofey/flowise-trace/releases/latest"><img src="https://img.shields.io/github/v/release/akatimofey/flowise-trace?label=release" alt="Latest release"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue" alt="MIT License"></a>
  <img src="https://img.shields.io/badge/platform-Windows%20x64-0078D6" alt="Windows x64">
  <a href="https://github.com/akatimofey/flowise-trace/actions/workflows/ci.yml"><img src="https://github.com/akatimofey/flowise-trace/actions/workflows/ci.yml/badge.svg?branch=main" alt="CI"></a>
</p>

## Overview

Flowise engineers often need to retrieve complete execution logs for debugging, regression testing, and AI-assisted
investigation. Flowise Trace simplifies this workflow with a compact native Windows interface.

## Features

- **Single execution export** by Execution ID.
- **Agentflow V2 batch export**: the most recently updated executions of one agentflow.
- **Agentflow UUID and canvas URL** support (`…/v2/agentcanvas/{id}`).
- **Configurable number of executions** per batch (1–10,000).
- **Automatic pagination** of the Flowise executions list.
- **Bounded parallel downloads** (three at a time) with retries for transient errors and cancellation.
- **Complete structured JSON export**: the full execution response, with `executionData` expanded from its JSON string
  into JSON; all other properties are kept unchanged and in order.
- **Date-organized output directories** next to the executable.
- **Agent names in export filenames** and batch folder names.
- **Secure Windows credential storage** with DPAPI (current user).
- **Portable executable**: one file, no installer, no administrator rights.
- **No separate .NET runtime installation** required.
- **No telemetry**, no update checks, no background network activity.
- **No embedded AI service**: execution data is never sent anywhere except the Flowise server you configure.

## Screenshots

<p align="center">
  <img src="assets/screenshots/single-export.png" width="400" alt="Single execution mode">
  <img src="assets/screenshots/batch-export.png" width="400" alt="Agentflow batch mode">
</p>
<p align="center">
  <img src="assets/screenshots/settings.png" width="370" alt="Settings dialog with a successful connection check">
  <img src="assets/screenshots/about.png" width="370" alt="About dialog">
</p>

The screenshots show the real application connected to a synthetic Flowise instance (`https://flowise.example.com/`)
with demo agentflows.

## Download

**[Download the latest release](https://github.com/akatimofey/flowise-trace/releases/latest)**: `FlowiseTrace-win-x64.exe`
and `SHA256SUMS.txt`.

Check the download in PowerShell and compare the hash with the value in `SHA256SUMS.txt`:

```powershell
Get-FileHash .\FlowiseTrace-win-x64.exe -Algorithm SHA256
```

## Quick start

1. Download `FlowiseTrace-win-x64.exe`.
2. Place it in a writable folder, for example `Documents\FlowiseTrace`, and start it.
3. Open **Settings** (gear icon).
4. Enter the Flowise **Base URL** and an **API Key / Access Token**.
5. Enter a **Test Agentflow ID or URL** and click **Connect** to verify access.
6. Click **Save**.
7. Export an execution (**Single execution**, paste an Execution ID) or download a batch (**Agentflow batch**, paste an
   Agentflow ID or canvas URL and set the number of executions).

The API key or access token must be allowed to read executions in your Flowise instance. Whether a given key works
depends on how your Flowise deployment manages permissions.

## Output structure

```text
FlowiseTrace-win-x64.exe
executions/
    2026-12-02/
        single/
            16-32-05_Demo_Product_Assistant_<execution-id>.json
        16-45-10_Demo_Support_Agent_20/
            001_<execution-id>.json
            002_<execution-id>.json
            …
```

- **Single** files are named `HH-mm-ss_<agent>_<execution-id>.json` after the execution's creation time (local time).
  Exporting identical content again reuses the existing file; changed content is saved as `_v2`, `_v3`, …
- **Batch** folders are named `HH-mm-ss_<agent>_<count>` after the start time. Files are numbered in the order of the
  Flowise executions list: most recently updated first. If fewer executions exist, the result says so.
- Files are never overwritten. Each file is UTF-8, indented JSON.

## Compatibility and requirements

- **Windows x64.** Tested on Windows 11. Windows 10 x64 is a supported target of the executable but has not been
  tested.
- **No .NET installation needed**: the .NET runtime is included in the executable.
- **Flowise with Agentflow V2** and its executions API: `GET /api/v1/executions/{id}` and
  `GET /api/v1/executions?agentflowId=…&page=…&limit=…`.
- **API access**: an API key or access token that can read executions. It is sent as `Authorization: Bearer` and
  `x-api-key`. Deployments that require a browser sign-in or another authentication layer in front of Flowise are not
  supported.
- **Latest executions** means the order returned by Flowise: by last update time, newest first.
- HTTPS Base URLs; plain HTTP only for `localhost`. Redirects are not followed.

Technical details: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

## Security and privacy

- **Credentials** are encrypted with Windows DPAPI for the current user and stored in
  `%LOCALAPPDATA%\FlowiseTrace\settings.json`. They are never written in plain text, to logs, to error messages or into
  exported files, and are sent only to the configured Base URL.
- **Execution logs stay local.** They are saved only in the `executions` folder next to the executable and are not
  sent to any third-party or AI service.
- **Exported JSON can contain sensitive information** such as prompts, tool inputs and outputs, and customer data. You
  are responsible for storing exports securely and sharing them only where permitted.
- **No telemetry, no analytics, no update checks.** The GitHub and LinkedIn links in About open in your browser only
  when you click them.
- **Unsigned executable.** The release is not code-signed, so Windows SmartScreen may show a warning. Verify the
  SHA-256 hash against `SHA256SUMS.txt` before running it. Keep Microsoft Defender and SmartScreen enabled.

To report a vulnerability, see [SECURITY.md](SECURITY.md).

## Build from source

Requirements: Windows 10/11 x64, [.NET SDK](https://dotnet.microsoft.com/download/dotnet/10.0) 10.0.404 or a later
10.0 feature band (pinned in `global.json`), PowerShell 7.

```powershell
git clone https://github.com/akatimofey/flowise-trace.git
cd flowise-trace

dotnet build FlowiseTrace.sln -c Release                    # build
dotnet run --project tests/FlowiseTrace.Tests -c Release    # tests (offline)
pwsh -File scripts/build-release.ps1                        # tests + self-contained publish
```

`scripts/build-release.ps1` writes `release/FlowiseTrace-win-x64.exe`, `release/SHA256SUMS.txt` and
`release/THIRD-PARTY-NOTICES.txt`. The build is deterministic: the same sources and SDK produce a byte-identical
executable.

## Development approach

Flowise Trace was developed using a human-led, AI-assisted engineering workflow. AI coding agents assisted with
implementation, code review, testing, and documentation. Product vision, architectural decisions, functional
requirements, and final acceptance remain under human ownership. The project is maintained by its author, who takes
responsibility for its quality, security, and technical direction.

## Author

**Anatolii Timofieiev**: AI agents, conversational AI, contact center technologies, and developer tooling.

[LinkedIn](https://www.linkedin.com/in/atimofieiev/) · [GitHub](https://github.com/akatimofey)

## License

Flowise Trace is released under the [MIT License](LICENSE). Components bundled into the executable are listed in
[THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).

Flowise Trace is an independent community project. It is not affiliated with, endorsed by, or sponsored by FlowiseAI.
