# Changelog

All notable changes to Flowise Trace are documented in this file.
The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the project follows
[Semantic Versioning](https://semver.org/).

## [0.1.0] — Initial release

Released on 2026-12-02.

### Added

- Single export: save one Flowise Agentflow V2 execution by Execution ID as a JSON file.
- Batch export: download the N most recently updated executions of an agentflow by Agentflow ID or canvas URL.
- `executionData` expanded from its JSON string into structured JSON; all other properties kept unchanged and in order.
- Output organized by date and agentflow name; identical re-exports reuse existing files, changed content gets a new
  version, files are never overwritten.
- Settings with Base URL, API key or access token, and a test agentflow for the connection check.
- Credential storage encrypted with Windows DPAPI (current user).
- Retries for transient errors, cancellation, clear error messages without response bodies or credentials.
- Light and dark theme following Windows; About dialog.
- Portable self-contained single-file executable for Windows x64.

[0.1.0]: https://github.com/akatimofey/flowise-trace/releases/tag/v0.1.0
