# Changelog

All notable changes are recorded here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and versions follow
[Semantic Versioning](https://semver.org/).

## [Unreleased]

### Added

- Server with health and version endpoints. It creates and updates its tables
  in PostgreSQL, and makes sure that only one server uses a database.
- `migrate` command for databases where the server may not change tables.
- Empty frame of the web client.
- Development stack that starts PostgreSQL, Meety, LiveKit, the server and the
  web client with one command.
- Logs, traces and metrics with OpenTelemetry. Off unless a receiver is set.
