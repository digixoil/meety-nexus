# Development

## What you need

- .NET SDK 10
- Node.js 24 or newer
- Docker

## Start everything

```bash
(cd src/Meety.Nexus.Web && npm ci)      # once
(cd src/Meety.Nexus.Admin && npm ci)    # once
dotnet run --project src/Meety.Nexus.AppHost
```

This starts PostgreSQL, Meety and LiveKit in containers, and the Nexus server
and the two web applications as normal processes that you can debug. In Visual Studio or
Rider, start the project `Meety.Nexus.AppHost`. Ctrl+C stops everything.

| Address | What |
|---|---|
| `http://127.0.0.1:5183` | Nexus |
| `http://127.0.0.1:5184` | Nexus Admin |
| `http://127.0.0.1:8090/version` | Nexus server |
| `http://127.0.0.1:8180` | Meety |
| Printed at the start, port 17400 | Dashboard with states, logs and traces |

Meety's own development stacks use other ports, so both can run at the same
time. PostgreSQL is on port 5442 and LiveKit on 7980 to 7982.

Passwords and keys are generated at the first start and stored outside the
repository. The database stays between starts. To begin with an empty one, stop
the stack and run `docker volume rm meety-nexus-dev-database`.

LiveKit needs the address of this machine in the local network. If it is not
found, or the wrong one is used, set it:

```bash
dotnet user-secrets --project src/Meety.Nexus.AppHost set LiveKit:MediaAddress 192.168.1.20
```

### Create users

There is no public registration. While the stack runs, create a user and a
one-time code:

```bash
dotnet run --no-build --project src/Meety.Nexus.Server -- user create alice --name "Alice"
dotnet run --no-build --project src/Meety.Nexus.Server -- code create alice
```

Open `http://127.0.0.1:5183` and sign in with the code. To call somebody, sign
in as a second user in another browser or a private window.

A program signs in like this and gets a token for its further requests:

```bash
curl -X POST http://127.0.0.1:8090/api/v1/devices -H "Content-Type: application/json" \
  -d '{"code":"<code>","deviceName":"Terminal"}'
curl http://127.0.0.1:8090/api/v1/me -H "Authorization: Bearer <token>"
```

### Create an administrator

```bash
dotnet run --no-build --project src/Meety.Nexus.Server -- admin create root
```

Open the link that it shows and set a password. From then on you can do the
rest in Nexus Admin.

Use Chrome, Edge or Firefox for local development. Safari keeps the sign-in
only with HTTPS.

### Use another Meety image

The stack uses a released version of Meety. For another one, set the image, the
tag or both, as a user secret like above or for one start:

```bash
Meety__Image=meety Meety__Tag=local dotnet run --project src/Meety.Nexus.AppHost
```

This works with an image that you built yourself or with a tag that an
integration branch of Meety publishes. Docker does not look for a newer image
under a tag that it already has: run `docker pull` first.

### Use a Meety that runs already

For working on both at the same time. Start Meety's own development stack with
its integration API, store the key of that API once and start the other
profile:

```bash
dotnet user-secrets --project src/Meety.Nexus.AppHost set Meety:ApiKey <key>
dotnet run --project src/Meety.Nexus.AppHost --launch-profile nexus-running-meety
```

The profile expects Meety's server at `http://127.0.0.1:8080` and its pages at
`http://127.0.0.1:5173`. Other addresses go into `Meety:ApiUrl` and
`Meety:PublicUrl`.

## Start only the server

With any PostgreSQL 18. Store the settings once, outside the repository. Meety
is only needed when a call is accepted:

```bash
cd src/Meety.Nexus.Server
dotnet user-secrets set "Nexus:Database:ConnectionString" \
  "Host=127.0.0.1;Port=5432;Database=nexus;Username=nexus;Password=<password>"
dotnet user-secrets set "Nexus:PublicBaseUrl" "http://127.0.0.1:5183"
dotnet user-secrets set "Nexus:Meety:PublicUrl" "<address of a Meety>"
dotnet user-secrets set "Nexus:Meety:ApiKey" "<key of its integration API>"
dotnet run
```

`http://127.0.0.1:8090/health/ready` answers `Healthy` as soon as the server
has created its tables. `npm run dev` in `src/Meety.Nexus.Web` starts the web
client at `http://127.0.0.1:5183`; it passes requests on to the server. For
Nexus Admin, set `Nexus:Admin:PublicBaseUrl` to `http://127.0.0.1:5184` and run
`npm run dev` in `src/Meety.Nexus.Admin`.

## Settings

| Setting | Meaning |
|---|---|
| `Nexus:PublicBaseUrl` | Address of the web client as browsers use it, without a path. Required. HTTPS, except on this machine |
| `Nexus:Database:ConnectionString` | PostgreSQL. Required |
| `Nexus:Database:MigrateAtStart` | Update the tables at the start. Default `true` |
| `Nexus:Meety:PublicUrl` | Address of Meety as people open it, without a path. Links to meetings must have it. Required. HTTPS, except on this machine |
| `Nexus:Meety:ApiUrl` | Address for requests of the server, for example in a container network. Default: the public one |
| `Nexus:Meety:ApiKey` | Key of Meety's integration API. Required |
| `Nexus:Admin:PublicBaseUrl` | Address of Nexus Admin as browsers use it, without a path. Not the one of the web client. HTTPS, except on this machine. Empty by default: there is no Nexus Admin and its port is closed |
| `Nexus:Admin:ListenUrl` | Where the server listens for Nexus Admin. Default `http://127.0.0.1:8091` |
| `Nexus:Admin:SocketPath` | Socket for the commands below. Its folder must be open to the server's user only; the server creates it like that. Default: `meety-nexus/admin.sock` in the user's folder for application data |
| `Nexus:Accounts:CodeHours` | How long a code from the operator is valid. Default 24 |
| `Nexus:Accounts:OwnCodeMinutes` | How long a code from an own device is valid. Default 10 |
| `Nexus:Accounts:CodesPerMinute` | Codes that a user can create. Default 10 |
| `Nexus:Accounts:EnrolmentsPerMinute` | Attempts to sign in a device, per address. Default 10 |
| `Nexus:Accounts:SearchesPerMinute` | Searches per user. Default 60 |
| `Nexus:Devices:RemoveAfterUnusedDays` | Signs out devices that had no contact for so many days. Empty by default: devices stay until somebody removes them |
| `Nexus:Audit:KeepDays` | How long audit records stay. Default 365 |
| `Nexus:Calls:ConnectingSeconds` | Time for a device to report that it rings. Default 20 |
| `Nexus:Calls:RingingSeconds` | Time to answer. Default 45 |
| `Nexus:Calls:ProvisioningSeconds` | Time to create the meeting. Default 30 |
| `Nexus:Calls:ReadyMinutes` | After this time a call ends by itself; the meeting does not. Default 120 |
| `Nexus:Calls:HistoryDays` | How long calls stay in the history. Default 30 |
| `Nexus:Calls:StartsPerMinute` | Calls that a user may start. Default 10 |

As environment variables, write two underscores instead of the colon:
`Nexus__Database__ConnectionString`.

## Logs, traces and metrics

The server sends them with OpenTelemetry, but only if you name a receiver with
the standard variables, for example `OTEL_EXPORTER_OTLP_ENDPOINT`. The
development stack does this for its dashboard. The server removes paths,
search texts, browser names and addresses of callers from the traces of
requests.

## Commands

| Command | Effect |
|---|---|
| none | Runs the server |
| `migrate` | Updates the tables and stops. No server may be running |
| `user create <login name> [--name <display name>]` | Creates a user |
| `user list [<part of a name>]` | Users with their devices |
| `user edit <login name> [--login <new>] [--name <new>]` | Renames a user |
| `user disable <login name>` | Signs out all devices, withdraws the code and ends the present call. Nobody finds the user any more |
| `user enable <login name>` | The user exists again, without devices. Create a code next |
| `user delete <login name> --yes` | Removes the user and everything that belongs to them. Without `--yes` it only says what it would do |
| `code create <login name>` | Shows a new one-time code. Earlier codes of this user stop working |
| `code withdraw <login name>` | The unused code stops working |
| `device list <login name>` | Devices with their IDs and last contact |
| `device remove <login name> <device ID>` or `--all` | Signs out one device or all, and withdraws the unused code |
| `admin create <name>` | Creates an administrator and shows a link to set the password. It is valid for 30 minutes |
| `admin list` | Administrators |
| `admin reset <name>` | Ends the sessions and the password, and shows a new link |
| `admin remove <name>` | Removes an administrator |
| `status` | State of the server, the database, calls and Meety |
| `revoke-all --yes` | Signs out all devices of all users, withdraws all codes and ends all calls |
| `cleanup [--yes]` | After restoring a backup: shows, or removes, temporary data from before the last start |
| `keys renew --yes` | New encryption keys. Ends the present calls |

All but the first two ask the running server through its socket. They end with
0, or with 1 and a message.

## Exit codes of the server

| Code | Meaning |
|---|---|
| 0 | Stopped normally |
| 1 | Unexpected error |
| 2 | A setting is missing or wrong |
| 3 | The database could not be reached or used at the start |
| 4 | Another server uses the same database or the same socket |
| 5 | The tables do not fit this version |

## Tests and gates

```bash
ci/gates.sh          # everything
ci/gates.sh dotnet   # server
ci/gates.sh web      # web applications
```

| Project | Checks |
|---|---|
| `Meety.Nexus.UnitTests` | Rules without a database, and which folder may use which |
| `Meety.Nexus.IntegrationTests` | The real server with a real PostgreSQL, also with broken connections and after a crash of either; a stand-in for Meety, and the released Meety for what Nexus expects of it |
| `Meety.Nexus.E2E` | A browser signs in; two people call each other, meet, and hear and see each other with simulated devices; one loses the network and gets it back; three tabs ring once, also in Firefox and WebKit; an administrator lets somebody in and out again. Needs the development stack |

The integration tests start PostgreSQL, Meety and LiveKit with Docker. To use
an existing PostgreSQL instead, put its connection string into
`NEXUS_IT_POSTGRES`. **Use one that serves nothing else:** the tests kill its
processes to see what happens after a crash, and leave their databases behind.
The account must be a superuser. `NEXUS_IT_MEETY` does the same for Meety. It needs the settings in `.woodpecker/ci.yaml`, and no meeting
may be running.

The versions of the three images are in `.woodpecker/ci.yaml`, in the test
project and in the AppHost. A gate checks that they agree.

```bash
ci/apphost-check.sh
```

starts the development stack, checks it, runs the browser test and stops it
again. Run it after changing the stack or an image version. It needs a browser:
run `npx playwright install chromium` in `src/Meety.Nexus.E2E` once, or set
`NEXUS_CHECK_BROWSER=container` to use the one in Playwright's image.

## Change an API

Other programs rely on the Client API. After a change, write the descriptions and the types
of the web applications again, and look at the difference:

```bash
NEXUS_UPDATE_DESCRIPTIONS=1 dotnet test --project src/Meety.Nexus.IntegrationTests
(cd src/Meety.Nexus.Web && npm run api-types)
(cd src/Meety.Nexus.Admin && npm run api-types)
```

Adding a field or a problem type is fine. Removing or renaming one, or giving
it another meaning, needs a new version of the API.

## Change the tables

```bash
dotnet tool restore
cd src/Meety.Nexus.Server
dotnet ef migrations add <Name> -o Storage/Migrations
```

Never change a migration that has been released.

## Dependencies

Versions are in `src/Directory.Packages.props`, separately for the application
and the tests. Lock files are part of the repository. After changing a version,
run `dotnet restore src/Meety.Nexus.slnx --force-evaluate`.
