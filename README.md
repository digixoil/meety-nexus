<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="doc/branding/banner/meety-nexus-banner-dark.svg">
    <img alt="Meety Nexus" src="doc/branding/banner/meety-nexus-banner-light.svg" width="100%">
  </picture>
</p>

# Meety Nexus

**Call people on your own server.** Meety Nexus adds accounts, ringing and
accepting to [Meety](https://github.com/russlank/meety), the self-hosted video
meetings: press a name, it rings on the other side, and after accepting, both
talk in a Meety meeting.

<p>
  <img src="doc/images/start.png" height="420" alt="People, calls and devices">
  &nbsp;
  <img src="doc/images/incoming-phone.png" height="420" alt="An incoming video call on a phone">
</p>

- Runs in the browser, with nothing to install for users.
- No registration and no passwords: people sign in with a code from you.
- All devices of a person ring; one accepts.
- Personal directory, history with missed calls, ringing tones, notifications.
- [Nexus Admin](doc/admin-guide.md) for the people who run it, with audit records.
- [A documented API](doc/client-api.md) for other clients.
- Everything stays on your server. Nothing is sent to others.

**State:** version 0.1 is being prepared; there is no release yet.

## How it works

```mermaid
sequenceDiagram
    participant A as Alice
    participant N as Nexus
    participant B as Bob
    participant M as Meety
    A->>N: Call Bob
    N->>B: It rings
    B->>N: Accept
    N->>M: A meeting, please
    M-->>N: Link
    N-->>A: Link
    N-->>B: Link
    A->>M: Sound and picture
    B->>M: Sound and picture
```

Nexus arranges the call; the conversation takes place in Meety. Meety stays
usable without Nexus.

## Try it

You need Docker. This starts Nexus, PostgreSQL, Meety and LiveKit on your
computer:

```bash
git clone https://github.com/russlank/meety-nexus.git
cd meety-nexus
docker build -t meety-nexus:local .
cd deploy/compose
./setup.sh local
sed -i 's#^NEXUS_VERSION=.*#NEXUS_IMAGE=meety-nexus\nNEXUS_VERSION=local#' .env
docker compose up -d --wait
./nexus user create alice && ./nexus code create alice
./nexus user create bob && ./nexus code create bob
```

Open the two links in two different browsers, and call. For a server:
[Deployment](doc/deployment.md).

## Documentation

| For | Read |
|---|---|
| Users | [User guide](doc/user-guide.md) |
| Administrators | [Guide to Nexus Admin](doc/admin-guide.md) |
| Operators | [Deployment](doc/deployment.md), [configuration](doc/configuration.md), [operations](doc/operations.md), [security and privacy](doc/security.md) |
| Developers of clients | [Client API](doc/client-api.md), [Admin API](doc/admin-api.md) |
| Developers of Nexus | [Development](doc/development.md), [architecture](doc/architecture.md), [contributing](CONTRIBUTING.md) |

[All documents](doc/README.md) · [Changelog](CHANGELOG.md) · [Report a vulnerability](SECURITY.md)

## Parts

| Folder | Content |
|---|---|
| [src/Meety.Nexus.Server](src/Meety.Nexus.Server) | Server: ASP.NET Core 10 with PostgreSQL 18 |
| [src/Meety.Nexus.Web](src/Meety.Nexus.Web) | Client in the browser: React and Vite |
| [src/Meety.Nexus.Admin](src/Meety.Nexus.Admin) | Nexus Admin: React and Vite |
| [deploy/compose](deploy/compose) | Installation with Docker Compose |
| [ci](ci) | Quality gates and checks, the same locally and in CI |

## License

[MIT](LICENSE). Both web applications contain the typeface Manrope under the SIL
Open Font License 1.1; they hand out its text at `/licenses/manrope-OFL.txt`.
