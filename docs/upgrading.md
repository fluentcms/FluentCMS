# Upgrade guides

Each release has notes that name what it changes and what breaks a plugin or a host built on the release before:

- [1.5.0](releases/1.5.0.md)
- [1.4.0](releases/1.4.0.md)
- [1.3.0](releases/1.3.0.md)
- [1.2.0](releases/1.2.0.md)
- [1.1.0](releases/1.1.0.md)
- [1.0.0](releases/1.0.0.md)
- [1.0.0-preview.4](releases/1.0.0-preview.4.md)
- [1.0.0-preview.3](releases/1.0.0-preview.3.md)
- [1.0.0-preview.2](releases/1.0.0-preview.2.md)
- [1.0.0-preview.1](releases/1.0.0-preview.1.md)

The [change log](../CHANGELOG.md) lists every release. From 1.0.0 the contract packages follow semantic versioning and a release upgrades the database of the release before it in place, with its migrations; a preview could break the contract and made no promise to upgrade a database ([releasing](releasing.md)).
