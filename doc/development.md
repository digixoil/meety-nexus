# Development

## What you need

- .NET SDK 10
- Node.js 24 or newer
- Docker

## Start everything

```bash
cd src/Meety.Nexus.Web && npm ci && cd -     # once
dotnet run --project src/Meety.Nexus.AppHost
```

This starts PostgreSQL, Meety and LiveKit in containers, and the Nexus server
and web client as normal processes that you can debug. In Visual Studio or
Rider, start the project `Meety.Nexus.AppHost`. Ctrl+C stops everything.

| Address | What |
|---|---|
| `http://127.0.0.1:5183` | Nexus |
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

With any PostgreSQL 18. Store the connection once, outside the repository:

```bash
cd src/Meety.Nexus.Server
dotnet user-secrets set "Nexus:Database:ConnectionString" \
  "Host=127.0.0.1;Port=5432;Database=nexus;Username=nexus;Password=<password>"
dotnet run
```

`http://127.0.0.1:8090/health/ready` answers `Healthy` as soon as the server
has created its tables. `npm run dev` in `src/Meety.Nexus.Web` starts the web
client at `http://127.0.0.1:5183`; it passes requests on to the server.

## Settings

| Setting | Meaning |
|---|---|
| `Nexus:Database:ConnectionString` | PostgreSQL. Required |
| `Nexus:Database:MigrateAtStart` | Update the tables at the start. Default `true` |

As environment variables, write two underscores instead of the colon:
`Nexus__Database__ConnectionString`.

## Logs, traces and metrics

The server sends them with OpenTelemetry, but only if you name a receiver with
the standard variables, for example `OTEL_EXPORTER_OTLP_ENDPOINT`. The
development stack does this for its dashboard. The server removes paths,
search texts, browser names and addresses of callers from the traces of
requests.

## Exit codes

| Code | Meaning |
|---|---|
| 0 | Stopped normally |
| 1 | Unexpected error |
| 2 | A setting is missing or wrong |
| 3 | The database could not be reached or used at the start |
| 4 | Another server uses the same database |
| 5 | The tables do not fit this version |

## Tests and gates

```bash
ci/gates.sh          # everything
ci/gates.sh dotnet   # server
ci/gates.sh web      # web client
```

| Project | Checks |
|---|---|
| `Meety.Nexus.UnitTests` | Rules without a database, and which folder may use which |
| `Meety.Nexus.IntegrationTests` | The real server with a real PostgreSQL, also with broken connections |
| `Meety.Nexus.E2E` | Two browsers with simulated microphones hear each other in a meeting. Needs the development stack |

The integration tests start PostgreSQL with Docker. To use an existing server
instead, put its connection string into `NEXUS_IT_POSTGRES`. The account must
be allowed to create databases and end connections; the tests leave their
databases behind.

```bash
ci/apphost-check.sh
```

starts the development stack, checks it, runs the browser test and stops it
again. Run it after changing the stack or an image version. It needs a browser:
run `npx playwright install chromium` in `src/Meety.Nexus.E2E` once, or set
`NEXUS_CHECK_BROWSER=container` to use the one in Playwright's image.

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
