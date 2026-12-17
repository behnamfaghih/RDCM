# RDCM screenshots

Screenshots of the installed RDCM build on Windows, using eight fictional connection profiles across Development, Production and Staging. All hostnames use `example.com`, and `EXAMPLE\demo.admin` is a sample username. No passwords or real server details are included. The live-session pictures and video also show one lab connection named after a disposable runner's generated computer name (see [A live session](#a-live-session)).

## Dark appearance

Grouped profiles, favourite stars and the session workspace.

![RDCM dark appearance with eight grouped profiles](overview-dark.jpg)

## Light appearance

The same connection workspace in light mode.

![RDCM light appearance with eight grouped profiles](overview-light.jpg)

## Profile editor

Host, port, username, group and notes, with separate Save and Save & connect actions.

![RDCM profile editor showing a fictional web server](profile-editor.jpg)

## Search

The query `web prod` finds the two production web servers.

![Multiword profile search showing two of eight connections](search.jpg)

## Compact favourites

Three starred connections in the compact, single-line list.

![Favourite profiles displayed in compact mode](favourites-compact.jpg)

## Command palette

Favourite connections and application commands, available from Go to… or Ctrl+Shift+P.

![RDCM command palette with favourite connections and commands](command-palette.jpg)

## A live session

A connected session in its tab, beside the grouped list, in the dark and light appearances.

![RDCM in dark mode with a connected Remote Desktop session in a tab](session-connected-dark.jpg)

![RDCM in light mode with a connected Remote Desktop session in a tab](session-connected-light.jpg)

## Failure and recovery

With the remote computer's Remote Desktop Services stopped, the tab explains the failure. **Check connection** adds what it found (the name resolves, port 3389 doesn't answer), and **Reconnect when available** waits and reconnects the same tab once the service is back.

![The failure panel after Check connection, with Try again, Reconnect when available and Copy details](session-check-connection.jpg)

![Reconnect when available waiting for the remote computer, with Cancel](session-reconnect-when-available.jpg)

[session-find-connect-recover.mp4](session-find-connect-recover.mp4) (50 seconds) shows the whole sequence: find the connection, connect with Ctrl+Enter, the failure, Check connection, Reconnect when available, and the same tab reconnecting.

These four pictures and the video come from the opt-in live lab (`.github/workflows/rdcm-live-lab.yml`, run 49992091433): a disposable GitHub-hosted Windows Server 2022 runner that connects to itself with a throwaway account created inside the job. "Lab Desktop" is the only connection that isn't one of the fictional demo profiles; its address is the runner's generated computer name, and the remote desktop is the runner's own (its desktop shortcuts were moved aside). Keys and clicks were synthetic. Frames are captures of RDCM's window only, taken twice a second and assembled in the job by an ffmpeg build downloaded there with a pinned SHA-256; RDCM doesn't use or ship it.

## Demo profiles and capture notes

[demo-profiles.json](demo-profiles.json) can be loaded with **Import** to reproduce the connection list. Import adds profiles; use an empty demo workspace to avoid mixing them with your own. Mark Developer Workstation, Database Server and Web Server 01 as favourites to reproduce the starred entries.

Captured on 24 November 2026 at 1266 × 793 pixels. A temporary host loaded the installed `RDCM.dll` and its original resources, using the existing `MainWindow(ProfileStore, AppSettingsStore)` constructor with isolated demo files. The installed application binary and normal user profile store were not modified. The JPEGs are direct window captures; no remote sessions were connected for these screenshots.
