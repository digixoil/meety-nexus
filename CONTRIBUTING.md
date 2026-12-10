# Contributing

Thanks for your interest in Meety Nexus! It is at an early stage, so please
open an issue before you start larger work.

1. Set up the project as described in [doc/development.md](doc/development.md)
   and read [doc/architecture.md](doc/architecture.md).
2. Keep changes small: one behavior per pull request.
3. Add tests, also for what can go wrong.
4. Never log names, codes, tokens, meeting links or connection strings.
5. Update the documentation and the *Unreleased* section of
   [CHANGELOG.md](CHANGELOG.md) when behavior or settings change.
6. Run `ci/gates.sh` before you push.

Commit messages: an imperative subject line of at most 72 characters, a blank
line, then what changed and why.
