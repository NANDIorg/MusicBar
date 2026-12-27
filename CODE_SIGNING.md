# Code signing policy

[MusicBar](https://github.com/NANDIorg/MusicBar) is an independent [MIT-licensed](LICENSE) Windows project. [Release v1.2.0](https://github.com/NANDIorg/MusicBar/releases/tag/v1.2.0) is unsigned. This policy describes how future signed releases will be produced if the project is accepted by the SignPath Foundation.

Attribution for releases signed under this policy only:

> Free code signing provided by [SignPath.io](https://about.signpath.io/), certificate by [SignPath Foundation](https://signpath.org/)

## Responsibilities

| Role | Maintainer | Responsibility |
| --- | --- | --- |
| Author and committer | [NANDIorg](https://github.com/NANDIorg) | Maintain source code, tests, build scripts and release configuration. |
| Reviewer | [NANDIorg](https://github.com/NANDIorg) | Review every change from non-committers before merging, including workflow and dependency changes. |
| Approver | [NANDIorg](https://github.com/NANDIorg) | Check the tag, source revision, build and requested files, then manually approve or reject each signing request in SignPath. |

Team members must use multi-factor authentication on GitHub and SignPath. The automation account may submit requests only.

## Release process

The [release workflow](.github/workflows/release.yml) builds both programs from the same commit on GitHub-hosted Windows runners. Branch builds run checks only. A release tag must match the [shared product version](src/ProductInfo.cs). The [artifact configuration](.github/signpath/ArtifactConfiguration.xml) specifies exactly which files may be signed.

| Windows x64 file | Purpose |
| --- | --- |
| `MusicBar.exe` | Taskbar widget for the desktop Yandex Music player |
| `MusicBar-Dock.exe` | Local performance dashboard and playback controls for a browser on the PC or a selected Android phone over USB |

Both files use the product name `MusicBar`, the same four-part version and the company name `NANDIorg`. Only these project executables are submitted. Windows, Yandex Music, the browser, drivers and Android SDK Platform-Tools are supplied separately.

Before publication the workflow [checks](.github/Check-Release.ps1) both file identities, versions and timestamped Authenticode signatures. Both must have a valid signature from the same SignPath Foundation certificate. The workflow calculates SHA-256 checksums over the signed files. A failed or unapproved request blocks publication.

For a signed release, open **Properties → Digital Signatures** on each downloaded EXE and verify the publisher and signature status. Compare the output of `Get-FileHash .\MusicBar*.exe -Algorithm SHA256` with that release's `SHA256SUMS.txt`.

## Privacy policy

MusicBar and MusicBar Dock send no telemetry to the project maintainers. Neither requests Yandex account credentials. They use Windows media, audio and accessibility APIs to display the track, artwork, playback state, volume and like status, and to apply playback commands. The desktop player may synchronize activity with Yandex under its [privacy policy](https://yandex.ru/legal/confidential/). Audio stays on the PC.

The widget can store its executable path in the current user's Windows startup registry key when the user enables automatic startup. [Removal instructions](README.md#данные-и-удаление) describe how to undo this change and remove either application.

Dock listens on IPv4 loopback on a random port. A local browser or a selected phone using USB debugging and an ADB reverse tunnel can access the dashboard with a per-run key. The browser keeps the key in session storage. The dashboard receives player information, artwork and up to 60 recent performance samples. Dock uses USB device names, serial numbers, connection status and transport IDs locally to select a device. Your browser, Android debugging tools and device may keep their own history or permissions.

When you save a dashboard layout, Dock writes a single number for the selected switches to `%LOCALAPPDATA%\MusicBar\dock-layout.txt`. The setting applies to all dashboards connected to this Windows user’s Dock session. Hiding an item only changes its visibility. The server continues sampling metrics and providing playback state to connected dashboards.

Closing the Dock window leaves the server running. **Exit** from the tray stops the server and attempts to remove the forwarding rule for this session. Close the dashboard tab and revoke USB debugging permissions on the phone if no longer needed.
