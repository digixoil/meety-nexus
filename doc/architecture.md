# Architecture

This describes what exists. It grows with the code.

Meety Nexus is one server with one PostgreSQL database and a client in the
browser.

```mermaid
flowchart LR
    W[Web client] --> N[Nexus server] --> D[(PostgreSQL)]
    N -- asks for a meeting --> M[Meety]
    W -. opens the link .-> M
```

## Folders of the server

The server is one project. Each folder has one concern, and a test checks
that it uses only what it may.

| Folder | Responsible for |
|---|---|
| `Accounts` | Users, devices, one-time codes, search, personal directory, settings of users |
| `Calls` | States and rules of calls, deadlines |
| `Meetings` | Getting a meeting from Meety, checking and encrypting its link |
| `Events` | Open event streams of the devices |
| `ClientApi` | Requests of communication clients, sign-in of devices |
| `Administration` | Administrators and their sessions, what they do with users, codes and devices, audit records, the state of the installation, help after an incident |
| `AdminApi` | Requests of operators, and the commands that send them |
| `Storage` | Tables, migrations, ownership of the database, changes, and the interface that is told about them |
| `Hosting` | Start, settings, entrances, errors, exit codes |
| `Diagnostics` | Health, version, logs, traces and metrics |

## Entrances

The server has separate entrances, each with its own kind of sign-in:

| Entrance | Serves | Who |
|---|---|---|
| Port for the client, 8090 | Client API `/api/v1` | Signed-in devices |
| Port for Nexus Admin, 8091 | Admin API `/admin/v1` | Signed-in administrators. Closed unless `Nexus:Admin:PublicBaseUrl` is set |
| Local socket | Admin API `/admin/v1`, and managing administrators | Whoever may open the socket: the server's own user |

Every connection is marked when it is accepted, and every endpoint says at
which entrance it exists and who may use it. An endpoint that does not say so
does not exist. Nothing in a request can change this, for example the host
name. At the port for the client, the administration looks like any unknown
address. The port for Nexus Admin does not have to be reachable from outside.

A test lists the endpoints that work without signing in: health, version,
signing in with a code, and signing in as an administrator.

## Signing in

There are no passwords. A user signs in a browser or program with a one-time
code and gets a random token, which is valid until the device is removed.

```mermaid
sequenceDiagram
    participant O as Operator
    participant N as Nexus
    participant D as Browser or program
    O->>N: code create alice
    N-->>O: One-time code
    O->>D: Passes on the code
    D->>N: Code and a name for the device
    N-->>D: Browser: cookie. Program: token
```

- The database holds only hashes of codes and tokens.
- A user has at most one unused code. Unknown, used, replaced and expired codes get the same answer.
- If two devices use a code at the same moment, the lock on the user lets one of them win.
- A browser gets the token in a cookie that pages cannot read and that is sent only to this address. A program sends it as `Authorization: Bearer`. If that header is present, the cookie does not count.
- A browser names the page that a request comes from (`Origin`). Changes are accepted only from Nexus' own address, so other pages cannot use somebody's sign-in. A request without `Origin` comes from a program and may not use the cookie.
- Attempts to sign in are limited per address, searches and new codes per user.

### Own devices

A user sees the devices in which they are signed in, adds another one, and
signs any of them out, also the present one.

| Request | Effect |
|---|---|
| `GET /api/v1/devices` | Name, when it signed in, last contact, whether it is connected, which one is asking |
| `POST /api/v1/devices/codes` | A one-time code for another device, valid for 10 minutes (`Nexus:Accounts:OwnCodeMinutes`) |
| `PATCH /api/v1/devices/{id}` | A new `name` |
| `DELETE /api/v1/devices/{id}`, `/current` | Signs the device out |

- **Removed means out at once.** The change deletes the device and the unused code of the user while the user is locked. Every other change checks the device again under the same lock. So whatever a removed device was doing has either happened completely before, or is refused. Then its streams are closed, also one that opens at the same moment.
- **A removed device cannot come back** with a code that it created before. Devices that were added earlier stay; the user checks the list.
- **A call goes on** if its device is removed. That device gets no link to the meeting any more. The user can hang up with another device; otherwise the call ends at its deadline.
- **The link `/#code=…`** only fills in the code. It is used when the person presses "Sign in". The part after `#` is not sent to servers.
- **The last contact** is written at most once an hour for each device, so it can be a little older than the truth. An open stream counts as contact.
- After the last device has signed out, only the operator can let the user back in.

**Unused devices** stay until somebody removes them. An operator can set a
number of days (`Nexus:Devices:RemoveAfterUnusedDays`). Then devices without
contact for so long are signed out, but never one with an open stream, and
none in the first 24 hours after a start: otherwise a long outage or an old
backup would sign out everybody.

### Personal directory

Each user keeps a list of people to find them again quickly. `GET
/api/v1/directory` returns it by name, `PUT` and `DELETE
/api/v1/directory/{userId}` change it. Nobody else can see it, and being in it
gives no rights: everybody can search for everybody. Somebody who was disabled
stays in the list with `canCall: false`; somebody who was deleted disappears.

### Administration

The operator creates, renames, disables, enables and deletes users, creates
and withdraws codes, and removes devices. These changes follow the same rules
as those of the users:

- **Disabling** ends the present call as if the user had cancelled, declined or hung up, signs out all devices and withdraws the unused code, in one change. Nobody finds the user any more. Enabling brings back neither devices nor code.
- **Deleting** does the same and then removes the user with devices, code, directory and settings. Others keep their calls with them, without a name. They are told, so that open pages drop the name too.
- **Removing a device** withdraws the unused code of the user as well.

## Administrators

Administrators have their own names and passwords. They are no users: they
cannot call anybody, and a user never becomes one. There is no first password.
Whoever can use the socket creates an administrator and gets a link that is
valid for 30 minutes and works once. With it the administrator sets a password
of 12 to 128 characters.

| Rule | |
|---|---|
| A session ends | 30 minutes after the last click or key, at most 12 hours after signing in. Asking for news does not keep it alive |
| The password is asked again | before deleting a user, changing the password, and everything under "After an incident", if it was not entered in the last 10 minutes |
| Attempts to sign in | 20 a minute per name and 10 per address |
| Lost password | `admin reset`. It ends all sessions of that administrator |

The session is a cookie that scripts cannot read. A request that changes
something must come from the page of Nexus Admin itself (`Origin`). Every change checks
the session once more when it is saved, so nothing happens after it has ended.

### Audit records

Every administrative change leaves a record in the same transaction: who, what,
when, and about whom. Without a record, nothing changes. Attempts to sign in
that failed are recorded as well, at most 100 an hour. A record contains IDs,
no names, codes or passwords; the list shows the names of today. So it does not
bring back the name of a deleted user. Records stay for 365 days
(`Nexus:Audit:KeepDays`). Each one is also written to the log.

### State of the installation

`GET /admin/v1/status` returns the state of the server, the database, users and
devices, calls, and Meety. A part that could not be determined is `null` and
does not hide the others. Each value is determined every few seconds at most,
however many administrators look. Nexus asks Meety for its version and whether
the integration API is on, without the key and without creating a meeting. It
does not know who is in a meeting or how good sound and picture are.

### After an incident

| Function | Effect |
|---|---|
| Sign out everybody | Signs out all devices, withdraws all codes and ends all calls. Administrators stay signed in |
| Clean up after a restore | Ends calls, and removes codes, sessions and remembered starts of calls, that are older than the last start of the server. What somebody has used since stays |
| New encryption keys, only on the command line | Ends the calls whose links were encrypted with the old keys. Nobody is signed out |

They work in small steps, so calls go on meanwhile, and can be started again if
they were interrupted.

## Calls

A call is one attempt of a user to reach another one. The server alone decides
its state; clients show it and ask for changes.

```mermaid
stateDiagram-v2
    [*] --> connecting
    [*] --> busy
    connecting --> ringing: a device reports that it rings
    connecting --> provisioning: accept
    ringing --> provisioning: accept
    provisioning --> ready: the meeting exists
    connecting --> unavailable: 20 s
    ringing --> missed: 45 s
    provisioning --> failed: no meeting, or 30 s
    ready --> ended: hang up, or 2 h
```

The recipient can also decline until the call is accepted (`declined`). The
caller can cancel until it is `ready`; hanging up before that has the same
effect (`cancelled`). `busy`, `unavailable`, `missed`, `declined`, `cancelled`,
`failed` and `ended` are final.

- **One call per user.** The table `active_calls` has the user as its key, so the database prevents a second one. Whoever calls somebody in a call gets `busy`.
- **Every state that is not final has a deadline.** It is applied before every look at a call and every action, so an action at the deadline or later is too late. A timer ends the calls that nobody asks about, also those that passed their deadline while the server was not running.
- **Repeating is safe.** An action that has been done already succeeds again without changing anything. A start carries a request ID chosen by the client; the same ID gives the same call until 10 minutes after its end.
- **One device accepts.** For the others the call has moved on.
- **Two who call each other** with the same type meet in one call: the second start accepts the first call.
- **A forgotten call** in the state `ready` can be named in the next start and is then ended by it.
- **Signed out means out.** Every action checks the device again while its user is locked.

Every answer contains the `revision` of the user, which grows with every
change to the calls, settings and devices of this user. A client ignores an
answer with a lower revision than it already knows. A refusal (`409`) contains
the same data as a success, so the client can continue from there. Calls of
other people look like calls that do not exist.

| Request | Effect |
|---|---|
| `POST /api/v1/calls` | Start: `requestId`, `userId`, `type` (`audio` or `video`), optional `endCall` |
| `GET /api/v1/calls/current` | Revision and present call |
| `GET /api/v1/calls/{id}` | One call, also if it is over |
| `POST /api/v1/calls/{id}/ringing` | This device rings |
| `POST /api/v1/calls/{id}/accept`, `decline`, `cancel`, `hang-up` | As named |
| `POST /api/v1/calls/{id}/join` | The link to the meeting, as `url`. Only while the call is `ready`, and only for the device that started and the one that accepted; others get `on-another-device` |

## History

Calls that are over stay for 30 days (`Nexus:Calls:HistoryDays`). What is left
of them is who, when, audio or video, and how they ended. Nexus does not know
how long people talked, because it does not see the meeting.

| Request | Effect |
|---|---|
| `GET /api/v1/calls` | The own calls that are over, newest first, 50 at a time. `missed=true` for missed ones only, `before={id}` for older ones. `newMissed` counts those the user has not seen |
| `POST /api/v1/calls/seen` | The user has seen the missed calls: they are not new any more, on any device |
| `DELETE /api/v1/calls` | Clears the own history, on all devices |

- **Missed** is a call that the user did not get to answer: nobody reacted, no device was reachable, the user was in another call, or the caller gave up. A declined call is not missed. The server decides this, so all clients agree.
- **Calling back** is an ordinary start with `otherUser.id` and the same `type`. `canCall` says whether it makes sense.
- **Each person clears only their own side.** The other one keeps the call. Once both have cleared it, or it is too old, the names are removed. What is left counts in the dashboard for 7 days and is then deleted.
- **Nothing disappears unseen.** `seen` and clearing name the `revision` of the history that is on the screen. If something has changed since, the answer is `409` `history-changed` and nothing happens. Without `revision`, a program clears everything there is.
- **A removed user** leaves the calls of others without a name (`otherUser` is `null`). A user in a call cannot be removed before the call is over.

A change to the history raises the revision of that user, so the event stream
tells the other devices. Clients fetch the first page again when the revision
has grown and no call is going on.

## Settings of a user

A user has the same settings on all devices. They are pairs of a key and a
text. Nexus stores them without knowing what they mean, so a client can add
its own ones without a change to the server.

| Request | Effect |
|---|---|
| `GET /api/v1/settings` | All settings and their `version` |
| `PATCH /api/v1/settings` | Changes the settings that are named in `settings`, all or none. `null` removes one. The others stay as they are |

**Rules for clients:**

1. Ignore keys that you do not know. Never remove or rewrite them: they belong to another client.
2. Treat a value that you do not know as if the setting were missing. It may come from a newer version.
3. A setting that only your client understands begins with its name, for example `web.` or `android.`. A setting for all clients has no such beginning and is listed here.
4. Fetch the settings again when `settingsVersion` differs from the version you have. It is part of every answer that has a `revision`, and a change raises the revision, so the event stream tells the other devices.
5. Store no secrets there. Every device of the user can read them.

| Key | Values | Meaning |
|---|---|---|
| `ring.sound` | `on`, `off` | Whether incoming calls make a sound. Missing means `on`. All clients respect it |
| `web.ringtone` | `classic`, `chime`, `soft` | Tone of the web client |

A key has up to 64 characters (`A`–`Z`, `a`–`z`, `0`–`9`, `.`, `_`, `-`) and
begins with a letter. A value has up to 2048 characters. A user has up to 200
settings. They are deleted with the user.

## Meetings

A call says whether the other person has accepted. The meeting is everything
after that and belongs to [Meety](https://github.com/russlank/meety). Nexus
asks Meety for one and hands out the link. It does not know who has opened the
link or whether the meeting is still running, and hanging up does not end the
meeting.

```mermaid
sequenceDiagram
    participant B as Recipient
    participant N as Nexus
    participant M as Meety
    participant A as Caller
    B->>N: accept
    Note over N: Save: provisioning
    N->>M: POST /integration/v1/meetings
    M-->>N: Link
    Note over N: Check, encrypt, save: ready
    N-->>A: call, revision 46
    N-->>B: call, revision 46
    A->>N: join
    N-->>A: Link
```

- **In the background.** A worker finds accepted calls in the database, so it does not matter whether the recipient's browser is still there. It asks for at most four meetings at a time.
- **Never two meetings for one call.** Before asking, the worker notes that it does. Calls that were waiting for Meety when the server stopped end as `failed` after the next start. Only the answer "busy, not started" is repeated, once.
- **The link opens in the conversation.** Nexus asks Meety to skip its page for choosing devices: the microphone is on, the camera only in a video call. The caller has chosen the type and the recipient has seen it before accepting. Meety honours this for 15 minutes and for the first opening; later the link leads to its usual page.
- **The work belongs to one ownership of the database** (see below). If the server loses the database while it waits for Meety, it gives up the request, does not ask again, and uses no answer that still comes. The call ends as `failed` when the database is back.
- **A late answer is of no use.** If the call is over when Meety answers, nobody gets the link. Meety ends a meeting that nobody enters.
- **The link must lead to the configured Meety.** Scheme, host and port are compared, a user name in the link is refused, and its last part must be the `key` of the meeting, as Meety promises. Nexus expects nothing else of the path.
- **The link is a secret,** because whoever has it can enter the meeting. It is stored encrypted, is readable only together with the ID of its call, and is deleted when the call ends. It appears in no log and no trace.

The key for the encryption is in the same database. A copy of the link column
alone is therefore of no use, but a copy of the whole database is. ASP.NET Core
writes a warning about this ("No XML encryptor configured") when it creates a
key. Keys are written like every other change, so only the owner of the
database can add one. After every takeover they are read again, because a
restored database may not have the newest one. If the key is lost, only the
calls that are `ready` end; nobody is signed out.

| Meety answers | The call | Log |
|---|---|---|
| `201` with a link that fits | `ready` | |
| `201` with any other link | `failed`, `unavailable` | Error: check `Nexus:Meety:PublicUrl` |
| `503` `server-busy` | One more attempt after `Retry-After`, if there is time | Warning if it stays busy |
| `503` `capacity-reached` | `failed`, `noFreeMeeting` | Warning |
| Nothing, or another `5xx` | `failed`, `unavailable` | Warning |
| `401`, `404`, `429` or anything else | `failed`, `unavailable` | Error with the likely reason |

`noFreeMeeting` and `unavailable` are values of `failure` in the answers about
a call.

## Events

A client learns about changes from an event stream (Server-Sent Events),
`GET /api/v1/events`. An event only says that there is something to fetch; it
contains no names and no state.

| Event | Data | The client |
|---|---|---|
| `sync` | `{}` | First event of every stream. Forgets the known revision and all requests that still run, and fetches the current state |
| `call` | `{"revision":44}` | Fetches the current state if the number is higher than the known one |
| `heartbeat` | `{}` | Nothing. It comes after 5 seconds without another event |

```mermaid
sequenceDiagram
    participant A as Caller
    participant N as Nexus
    participant B as Recipient
    B->>N: Open the stream
    N-->>B: sync
    B->>N: Current state?
    A->>N: Start a call
    Note over N: Save, then tell
    N-->>B: call, revision 44
    B->>N: Current state?
    N-->>B: Revision 44, connecting
    B->>N: ringing
```

**Rules for clients:**

1. After `sync`, accept the first current state whatever its revision is.
2. One fetch at a time. If news arrive meanwhile, fetch once more. Repeat a fetch that has failed.
3. Replace the shown state only with a higher revision. `call` in the answer to an action, and an answer about one call, say something about that call only.
4. If the shown call is no longer the current one, fetch it once by its ID to see how it ended.
5. Close a stream that was silent for 12 seconds, or that sends no `sync` within 5 seconds, and open a new one. Wait up to 1 second before the first attempt, then about 1, 2, 4, 8 and 10 seconds. Begin anew after a stream has sent `sync` and a heartbeat.
6. Respect `Retry-After`. After `401`, stop and ask for a new sign-in.
7. Count `secondsLeft` from the moment of sending the request.
8. When that time is over, or the computer has slept, stop presenting the call until the server has said what is true. Without a connection nobody else tells you.
9. Choose a random ID and send it with every attempt, `/events?stream=<id>`. A new stream then closes the earlier one with the same ID. A server may not notice for many minutes that a connection is broken; without the ID, broken streams count towards the limit.

**What the server promises:** every saved change is either passed to each open
stream of the users involved, or the stream is closed. A stream keeps only the
newest number, so nothing can overflow. Streams are closed when a client takes
nothing for 10 seconds, and when the server stops, loses the database or does
not know the result of a commit. A device can have 10 open streams; one more is
refused and does not close the others.

A reverse proxy must pass events on at once. Use HTTP/2 there, because
browsers allow only about six connections per server otherwise.

The times are part of this protocol and therefore not settings.

## Client API

[client-openapi-v1.json](api/client-openapi-v1.json) describes all requests,
answers and problems as OpenAPI 3.1. It is written from the code of the
server. A test fails if the two differ, so nobody changes the API by accident.
Fields and problem types may be added; clients ignore what they do not know.

## Web client

The client has four parts. A lint rule checks that each uses only what it may:

| Folder | Content | May use |
|---|---|---|
| `protocol` | Requests, event stream and the rules above | Nothing else |
| `app` | What the client does: sign in and out, manage devices, search, call, report ringing, choose the tone, fetch the link, follow the history and the settings | `protocol` |
| `platform` | What only a browser knows: whether the page is visible, the network is there and the computer has slept, the name of the device, opening and closing pages, sound, notifications, agreement between tabs | `app` |
| `ui` | Views in React | `app` |

`protocol` and `app` know neither React nor the page. The types in
`protocol/generated.ts` are written from the description of the Client API, so
a change that does not fit breaks the build.

- **Ringing is reported when somebody can notice the call:** it is on a visible page, it can be heard, or the system shows it. Otherwise the caller sees "Connecting…" and not "Ringing…".
- **Both sides hear it.** The called person hears their tone until somebody answers. The caller hears the waiting tone while the state is `ringing`, so it is never heard when nothing rings at the other end. The tones are calculated; there are no sound files.
- **One tab rings.** The tabs of a browser agree on it with a Web Lock. If that tab is closed, another one goes on. Browsers offer the lock only with HTTPS or on `localhost`; without it every tab rings.
- **The system can show a call, too,** also while another program is in front, if the user allows notifications. Again one tab does it, and the notification disappears as soon as somebody answers or mutes the call, or it is over. A click on it only brings the page to the front; the call is answered there. Where the page may not play a sound, the sound of the system stands in.
- **"Mute" is for one call in one browser.** The call goes on, other devices go on ringing, and it can still be answered. The setting `ring.sound` is for all calls on all devices.
- **Browsers allow sound only after a click or a key on the page.** Until then the page offers "Turn on sound", and leaves the ringing to a tab that may play.
- **Without a connection the call ends on the page at its deadline:** no tone, no buttons, "No connection". After reconnecting the page shows what became of it.
- **A page checks its stream at once** when it becomes visible or the network returns. After the computer has slept it opens a new one in any case. It notices the sleep because the time of day has moved on and the clock for timers has not; where that clock goes on, the silence is noticed as usual.
- **Browsers slow down a tab that has been hidden for some minutes:** its timers run only about once a minute. News from the server arrives all the same. But after the connection was lost, it can take about a minute until the page is connected again.
- **One click leads into the meeting.** Browsers allow a new tab only in a click, and when the meeting is ready nobody clicks. So calling and accepting open a second Nexus page at once. It follows the call and then becomes the meeting, without a connection back to Nexus. It closes by itself if the call comes to nothing. If the browser refuses the tab, "Open meeting" in the first page does the same.
- **The link stays in memory** and is dropped when the call ends.
- **Nexus never uses the camera or the microphone;** Meety does. The browser asks each person once whether Meety may, and Meety asks once for a name.
- **Missed calls count as seen when the page with the list is visible.** Until then the title of the page shows their number. They stay marked as new until the user comes back to the page the next time.
- **A start is repeated with the same request ID** if no answer comes, so one click never makes two calls.

## Nexus Admin

`Meety.Nexus.Admin` is an application of its own, with its own address. It
shares no code with the web client and uses only the Admin API. It has two
parts: `api` sends the requests and knows who is signed in, `ui` contains the
views.

- **When the session ends, the page shows nothing more.** It knows the end from `Nexus-Session-Ends` in every answer. Two minutes before, it says so.
- **Only a click or a key keeps the session alive.** The page then sends `Nexus-By-Person` with its next request. The overview fetches news every 5 seconds without it.
- **Something dangerous waits for the password.** If the server answers `confirmation-required`, the page asks for the password and repeats the request.
- **A code is shown once.** Leaving the page of the user removes it.
- **If Nexus does not answer,** the last values stay with a notice, and the page tries again by itself. It asks nothing while nobody can see it.

## Errors

Errors are `application/problem+json`. The `type`, for example
`urn:meety-nexus:code-not-valid`, keeps its meaning; texts may change. No
answer may be stored by browsers or proxies.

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
5. Tell the notifiers whose data have changed and which devices were removed.
   The result stays the same if this fails.

The row of a user is the lock for everything that belongs to that user.

**Cancelling.** A request can cancel a change only before its first
transaction begins. After that it is completed, even if the client has gone
and the change has to begin again.

**When something goes wrong:**

| Situation | Result |
|---|---|
| Waiting for a lock for more than 3 seconds | Refused, nothing changed |
| Another user turns out to be involved, for example the partner of a call | Begins again with all of them locked, for up to 3 seconds |
| Two changes in conflict, or connection lost before the commit | Repeated, three attempts in total |
| Connection lost during the commit | The server asks PostgreSQL whether the transaction was saved. Saved: continue normally. Not saved: repeat |
| PostgreSQL does not answer that question for 5 seconds | The result is reported as unknown. The change is not repeated |
| PostgreSQL says "saved", but has stopped or crashed since the change began | The same. After a crash PostgreSQL gives the ID of a lost transaction to a new one, so the answer may be about another change |

The work inside a change can therefore run more than once. It must not have
effects outside the database.

A client may repeat any request whose result it does not know: starting a call
carries a request ID, and an action that was done already is not done twice.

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
  regular check of the ownership are left out, and so are event streams,
  which last for hours.
- Getting a meeting is a trace of its own, `nexus.meeting.create`, with the ID
  of the call and the outcome. The requests of a call have the same ID, which
  is how you find what belongs together. Nexus sends Meety no trace IDs.
- A receiver that is away does not delay requests.

Besides the metrics of ASP.NET Core, .NET and Npgsql there are these. Labels
have few values and never contain names or IDs:

| Metric | Labels | Meaning |
|---|---|---|
| `nexus.calls.ended` | `type`, `outcome` | Calls that are over |
| `nexus.calls.time_to_ringing` | | From the start of a call until the first device rings |
| `nexus.meetings.request.duration` | `outcome` | How long Meety took |
| `nexus.streams.open` | | Open event streams |
| `nexus.streams.closed` | `reason` | Streams that were closed |
| `nexus.sign_ins` | `who`, `outcome` | Attempts of devices and administrators |
| `nexus.admin.actions` | `action` | What administrators do |
| `nexus.database.lock_wait` | | How long changes wait for each other |
