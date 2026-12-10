# Meety Nexus

Calls for [Meety](https://github.com/russlank/meety): people with an account
on your own server call each other and then talk in a Meety meeting.

**In development.** There is no release yet. A first call from one
browser to another works; managing devices, sound and notifications are
missing.

Meety stays usable without Nexus. Nexus adds accounts, ringing and accepting;
the conversation itself takes place in Meety.

## Parts

| Folder | Content |
|---|---|
| [src/Meety.Nexus.Server](src/Meety.Nexus.Server) | Server: ASP.NET Core 10 with PostgreSQL 18 |
| [src/Meety.Nexus.Web](src/Meety.Nexus.Web) | Client in the browser: React and Vite |
| [ci](ci) | Quality gates, the same locally and in CI |

## Documentation

- [Development](doc/development.md): build, run and test
- [Architecture](doc/architecture.md): how the parts work together
- [Client API](doc/api/client-openapi-v1.json): OpenAPI description for other clients
- [Contributing](CONTRIBUTING.md) and [security](SECURITY.md)
- [Changelog](CHANGELOG.md)

## License

[MIT](LICENSE)
