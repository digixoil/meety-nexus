# Architecture

This describes what exists. It grows with the code.

Meety Nexus is one server with one PostgreSQL database and a client in the
browser.

```mermaid
flowchart LR
    W[Web client] --> N[Nexus server] --> D[(PostgreSQL)]
```

## Folders of the server

The server is one project. Each folder has one concern, and a test checks
that it uses only what it may.

| Folder | Responsible for |
|---|---|
| `Storage` | Tables, migrations, ownership of the database, changes |
| `Hosting` | Start, settings, commands, exit codes |
| `Diagnostics` | Health, version, logs, traces and metrics |

## One server per database

Only one server may change a database. Two things work together:

1. **A lock.** The server holds an advisory lock on a connection of its own. A
   second server waits for it for 30 seconds, which is enough for an update,
   and then stops. If the first one crashes, PostgreSQL frees the lock.
2. **The name of the owner.** The table `instance` has one row with a random
   ID. Whoever gets the lock writes a new ID there. Every change compares it
   first and keeps the row locked until it is finished.

The second part is needed because a connection can break without the server
noticing. Another server could then get the lock while the first one still
works. With the ID, the new owner waits for changes that are still running,
and after that the old one can change nothing.

```mermaid
sequenceDiagram
    participant A as Old server
    participant P as PostgreSQL
    participant B as New server
    Note over A,P: Connection with the lock breaks
    B->>P: Take the lock
    B->>P: Write the new owner ID
    Note over B,P: Waits for running changes of A
    A->>P: Change: is the owner still me?
    P-->>A: No
    Note over A: Refuses the change and stops
```

When the server loses its lock, it refuses changes at once, is no longer
ready, and tries to get the lock back. It stops if another server has it.

## Changing data

All changes go through `Changes` in `Storage`. A change is one short
transaction:

1. Check the owner.
2. Lock the rows of the users involved, always in the order of their IDs, so
   that two changes cannot block each other.
3. Take the time. Somebody who waited past a deadline is too late.
4. Decide, save and commit.

The row of a user is the lock for everything that belongs to that user.

**Cancelling.** A request can cancel a change only before the transaction
begins. After that it is completed, even if the client has gone.

**When something goes wrong:**

| Situation | Result |
|---|---|
| Waiting for a lock for more than 3 seconds | Refused, nothing changed |
| Two changes in conflict, or connection lost before the commit | Repeated, three attempts in total |
| Connection lost during the commit | The server asks PostgreSQL whether the transaction was saved. Saved: continue normally. Not saved: repeat |
| PostgreSQL does not answer that question for 5 seconds | The result is reported as unknown. The change is not repeated |

The work inside a change can therefore run more than once. It must not have
effects outside the database.

## Health

| Address | Meaning |
|---|---|
| `/health/live` | The process answers |
| `/health/ready` | The database answers, and this server owns it. Checked every 5 seconds |
| `/version` | Product, version and commit |

## Logs, traces and metrics

The server exports them with OpenTelemetry if a receiver is configured.
`Telemetry` in `Diagnostics` decides in one place what may leave the server:

- A request is recorded with its route, for example `/api/people/{id}`, never
  with its real path, search text, browser or the address of the caller.
- Every request begins a new trace. Trace IDs sent by a client are ignored.
- Database calls are recorded with the text of the command, without values,
  and only as part of a request or other named work. Health checks and the
  regular check of the ownership are left out.
- A receiver that is away does not delay requests.
