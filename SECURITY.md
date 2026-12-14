# Security policy

## Reporting a vulnerability

Report vulnerabilities privately through [GitHub private vulnerability reporting](https://github.com/fluentcms/FluentCMS/security/advisories/new). Do not open a public issue or discuss the problem on Discord.

Include what you found, how to reproduce it, and which branch or version is affected. You will receive an acknowledgement within seven days and updates as the report is triaged and fixed. Credit is given in the advisory unless you ask otherwise.

## Supported versions

| Version | Security fixes |
| --- | --- |
| The latest 1.x release | Yes |
| Earlier 1.x releases | No: upgrade to the latest 1.x release |
| 1.0.0 previews (`1.0.0-preview.*`) | No |

Security fixes are released as a new 1.x version, so the fix for a version that is not the latest is to upgrade. The previews came before 1.0.0 and are unsupported. The versions and their notes are in the [changelog](CHANGELOG.md).

Earlier code under `archive/*` and the published 0.0.x packages are not maintained and receive no security fixes.
