# Documentation

| I want to | Read |
|---|---|
| call somebody | [User guide](user-guide.md) |
| try Nexus on my computer | [Deployment: on this computer](deployment.md#on-this-computer) |
| install Nexus on a server | [Deployment](deployment.md#choose-a-way) |
| install Nexus on Kubernetes | [Kubernetes example](../deploy/kubernetes/README.md) |
| reach Nexus Admin from elsewhere | [Nexus Admin at its own address](deployment.md#nexus-admin-at-its-own-address), and [its risk](security.md#nexus-admin-on-the-internet) |
| let users in and out | [Guide to Nexus Admin](admin-guide.md) |
| back up, restore, or react to an incident | [Operations](operations.md) |
| change a setting | [Configuration](configuration.md) |
| fix something that does not work | [Deployment: problems](deployment.md#problems) |
| know what is stored about people | [Security and privacy](security.md#privacy) |
| write a client | [Client API](client-api.md) |
| automate the administration | [Admin API](admin-api.md#which-way-to-use) |
| change Nexus itself | [Development](development.md), then [Architecture](architecture.md) |

## How it fits together

```mermaid
flowchart TB
    subgraph People
        U[Users]
        A[Administrators]
        O[Operators of the server]
        DEV[Developers of clients]
    end
    U --> UG[User guide]
    A --> AG[Guide to Nexus Admin]
    O --> DE[Deployment] --> CO[Configuration]
    DE --> OP[Operations] --> SE[Security and privacy]
    DEV --> CA[Client API] --> OA["OpenAPI files,<br>example client"]
    A -.-> AA[Admin API] --> OA
```

## All files

| File | Content |
|---|---|
| [user-guide.md](user-guide.md) | Signing in, calling, devices, common problems |
| [admin-guide.md](admin-guide.md) | Users, codes, overview, audit records, recovery |
| [deployment.md](deployment.md) | Three ways to install it, reverse proxies, own database, updates, problems |
| [configuration.md](configuration.md) | Every setting |
| [operations.md](operations.md) | Commands, backup and restore, incidents, health, logs, exit codes |
| [security.md](security.md) | What is protected, what you have to do, privacy |
| [client-api.md](client-api.md) | Guide and reference of the Client API |
| [admin-api.md](admin-api.md) | Guide and reference of the Admin API |
| [api/client-openapi-v1.json](api/client-openapi-v1.json), [api/admin-openapi-v1.json](api/admin-openapi-v1.json) | Descriptions for tools (OpenAPI 3.1) |
| [api/example-client.py](api/example-client.py) | A small client in Python |
| [architecture.md](architecture.md) | How Nexus works inside, and why |
| [development.md](development.md) | Build, run, test, publish |
| [branding](branding/README.md) | Logo, colours, icons |
