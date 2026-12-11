# Changelog

All notable changes are recorded here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and versions follow
[Semantic Versioning](https://semver.org/).

## [Unreleased]

### Added

- Example for Kubernetes with Kustomize: Nexus, PostgreSQL, both addresses and
  rules for the network ([guide](deploy/kubernetes/README.md)).
- Nexus Admin can be opened to everybody at an address of its own, also with
  Docker Compose: `NEXUS_ADMIN_ALLOWED_NETWORKS=0.0.0.0/0,::/0`. `verify.sh` warns
  about it. What that risks, and what is safer, is in the
  [security guide](doc/security.md#nexus-admin-on-the-internet).

## [0.1.0] - 2026-12-11

The first release: people on your server call each other by name, it rings on all
their devices, and after accepting they talk in a Meety meeting.

Tested with Meety 0.3.2 and PostgreSQL 18. How to begin:
[Deployment](doc/deployment.md).

### Added

- Logo, icons, colours and typeface that match those of Meety.
- Server with health and version endpoints. It creates and updates its tables
  in PostgreSQL, and makes sure that only one server uses a database.
- `migrate` command for databases where the server may not change tables.
- Web client: sign in with a code, find people, call them and accept. Both are
  then connected at once, with the camera on only in a video call. After a call,
  one click calls the same person again.
- Call history with missed calls, calling back from an entry, and clearing the
  own history. Calls are deleted after 30 days, or another time set by the
  operator.
- Ringing sound for both sides. The called person can mute a call, turn the sound
  off for all devices, and choose a tone.
- Notifications of the system for incoming calls, if the user allows them. Several
  tabs of a browser ring once and show one notification.
- Settings of a user in the Client API, as pairs of key and value. Every client
  can add its own ones.
- Description of the Client API for other programs.
- Development stack that starts PostgreSQL, Meety, LiveKit, the server and the
  web client with one command.
- Users, managed by the operator on the command line: create, list, rename,
  disable, enable and delete them, create and withdraw codes, and remove devices.
  Browsers and programs sign in with a one-time code and can search for other
  users.
- Nexus Admin, a web application of its own for the people who run the server:
  manage users, codes and devices, see the state of the installation and read the
  audit records.
- Administrators with their own names and passwords, created on the command line.
  Their changes are recorded: who did what, when, and about whom.
- State of the installation: server, database, users, devices, calls and Meety.
- After an incident or a restore: sign out everybody, remove temporary data from
  before the last start, and renew the encryption keys.
- Metrics of calls, meetings, event streams and sign-ins.
- Devices that were not used for a number of days can be signed out
  automatically. Off by default.
- Own devices: see them, rename them, sign them out, and add another one with a
  code, a link or a QR code.
- Personal directory: mark people to find them again and call them.
- Calls between two users: start, ring, accept, decline, cancel and hang up, with
  time limits.
- Needs Meety 0.3.2 or newer. Before Meety 1.0.0 a newer version can change its
  integration API, so every release of Nexus names the version it was tested with.
- A meeting from Meety for every accepted call. The two devices get its link,
  which is checked and stored encrypted.
- A call ends by itself when its meeting is over, so nobody stays "in a call" after
  forgetting to hang up.
- Nexus Admin asks for the password again before something dangerous, such as
  deleting a user or creating a code for one.
- Event stream that tells clients when a call has changed. The web client
  reconnects by itself.
- Logs, traces and metrics with OpenTelemetry. Off unless a receiver is set.
- Container image with the server and both web applications, for `amd64` and
  `arm64`. It runs without root and with a read-only file system.
- Installation with Docker Compose: on your own computer, on an empty server with
  certificates from Let's Encrypt, or beside a Meety that runs already.
  `setup.sh` writes the settings, `verify.sh` checks everything with a whole
  call, `backup.sh` saves the database, and `nexus` runs commands.
- Only networks that are named as proxies may say where a request comes from
  (`Nexus:Proxy:TrustedNetworks`).
- Refusals of both APIs always say their type, also to requests that accept only an
  event stream.
- Documentation: guides for users, administrators and operators, for both APIs,
  and about security and privacy, with pictures, and an example client in Python.

### Known limitations

- Calls ring only while Nexus is open in a browser. There are no push messages,
  so a phone cannot be called while the browser is in the background.
- Meety asks for a name when a browser joins its first meeting. It does not know
  the name from Nexus yet.
- Until version 1.0.0 both APIs can still change. The changelog says so.
- Administrators sign in with a password only; there is no second factor. Keep
  Nexus Admin closed to the outside.
- The `arm64` image has not been tried on such a machine yet. It has the same
  application files as the one for `amd64`.

[Unreleased]: https://github.com/russlank/meety-nexus/compare/v0.1.0...HEAD
[0.1.0]: https://github.com/russlank/meety-nexus/releases/tag/v0.1.0
