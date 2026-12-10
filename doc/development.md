# Development

## What you need

- .NET SDK 10
- Node.js 24 or newer
- Docker, for the tests and for a local PostgreSQL 18

## Run the server

Start a PostgreSQL for development:

```bash
docker run -d --name nexus-dev-db -p 127.0.0.1:5442:5432 \
  -e POSTGRES_USER=nexus -e POSTGRES_PASSWORD=development -e POSTGRES_DB=nexus \
  postgres:18.7
```

Store the connection once, outside the repository, and start the server:

```bash
cd src/Meety.Nexus.Server
dotnet user-secrets set "Nexus:Database:ConnectionString" \
  "Host=127.0.0.1;Port=5442;Database=nexus;Username=nexus;Password=development"
dotnet run
```

`http://127.0.0.1:8090/health/ready` answers `Healthy` as soon as the server
has created its tables.

## Run the web client

```bash
cd src/Meety.Nexus.Web
npm ci
npm run dev
```

The client is at `http://127.0.0.1:5183` and passes requests on to the server.

## Settings

| Setting | Meaning |
|---|---|
| `Nexus:Database:ConnectionString` | PostgreSQL. Required |
| `Nexus:Database:MigrateAtStart` | Update the tables at the start. Default `true` |

As environment variables, write two underscores instead of the colon:
`Nexus__Database__ConnectionString`.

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

The integration tests start PostgreSQL with Docker. To use an existing server
instead, put its connection string into `NEXUS_IT_POSTGRES`. The account must
be allowed to create databases and end connections; the tests leave their
databases behind.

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
