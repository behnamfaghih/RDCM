# RDPlex screenshots

RDPlex's own window with a fictional organisation's 26 connections, in the dark and light themes. Each picture follows your GitHub theme; the links under it open both versions at full size (1280 × 800).

[Overview](#overview) · [Search and tags](#search-and-tags) · [Go to…](#go-to) · [Connection editor](#connection-editor) · [Importing .rdp files](#importing-rdp-files) · [Add several connections](#add-several-connections) · [Production confirmation](#production-confirmation) · [Failure and recovery](#failure-and-recovery) · [Sessions](#sessions) · [How these were made](#how-these-were-made)

## Overview

Nested groups with environment labels, favourites, recent connections and three pinned saved views, and four session tabs. The branch offices' addresses are documentation addresses that never answer, so their tabs are honestly still connecting.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="overview-dark.png">
  <img src="overview-light.png" alt="RDPlex with grouped connections and four session tabs, the selected one connecting to Perth branch server">
</picture>

[Dark](overview-dark.png) · [Light](overview-light.png)

## Search and tags

`tag:web syd` keeps the connections tagged "web" whose details contain "syd", and highlights the matched words.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="search-dark.png">
  <img src="search-light.png" alt="The connection list filtered by tag:web syd, with syd highlighted in three host names">
</picture>

[Dark](search-dark.png) · [Light](search-light.png)

## Go to…

`Ctrl+Shift+P` opens one search for connections, sessions and commands. With nothing typed, the selected connection and its commands come first.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="go-to-dark.png">
  <img src="go-to-light.png" alt="Go to… listing SQL 01 and the commands for it, then recent connections">
</picture>

[Dark](go-to-dark.png) · [Light](go-to-light.png)

## Connection editor

Name, address, port, group, environment and tags, then sign-in, RD Gateway, Wake-on-LAN, display, local resources and notes. There is no password field: Windows asks when you connect.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="connection-editor-dark.png">
  <img src="connection-editor-light.png" alt="The Edit connection dialog for SQL 01 with its group, Production label and two tags">
</picture>

[Dark](connection-editor-dark.png) · [Light](connection-editor-light.png)

## Importing .rdp files

Five `.rdp` files, reviewed before anything is saved: two new connections, one similar to a saved one, one that is already saved, and one that goes through a Remote Desktop gateway. The last two are skipped, the gateway file with the reason. Passwords and display or local resource settings in the files are never applied.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="import-review-dark.png">
  <img src="import-review-light.png" alt="The import review: 3 to add and 2 to skip, with one exact duplicate and one similar connection">
</picture>

[Dark](import-review-dark.png) · [Light](import-review-light.png)

## Add several connections

A range such as `kiosk[01-08].wh.example.net` adds eight computers to one group with one user name, after the same review.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="add-several-dark.png">
  <img src="add-several-light.png" alt="Add several connections with a range of eight kiosks">
</picture>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="add-several-review-dark.png">
  <img src="add-several-review-light.png" alt="The review of the eight new kiosk connections">
</picture>

[Dark](add-several-dark.png) · [Light](add-several-light.png) · Review: [dark](add-several-review-dark.png) · [light](add-several-review-light.png)

## Production confirmation

A connection labelled Production asks before it connects. The question can be turned off in Settings.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="production-confirmation-dark.png">
  <img src="production-confirmation-light.png" alt="Connect to a production server? for SQL 01, with Connect and Cancel">
</picture>

[Dark](production-confirmation-dark.png) · [Light](production-confirmation-light.png)

## Failure and recovery

The print server's name doesn't resolve. The tab says what Remote Desktop reported, **Check connection** adds what it found (the name wasn't found, so port 3389 wasn't checked), and **Reconnect when available** keeps checking and reconnects the same tab once the computer answers.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="failure-recovery-dark.png">
  <img src="failure-recovery-light.png" alt="A failed tab with the Check connection result, Try again, Close tab, and Reconnect when available waiting with Cancel">
</picture>

[Dark](failure-recovery-dark.png) · [Light](failure-recovery-light.png)

## Sessions

**Go to… › Sessions** lists the open sessions with their state and filters them by state.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="sessions-dark.png">
  <img src="sessions-light.png" alt="The Sessions list in Go to…, with three sessions and their states">
</picture>

[Dark](sessions-dark.png) · [Light](sessions-light.png)

## How these were made

- **Script:** [`New-RdcmScreenshots.ps1`](../../.github/scripts/New-RdcmScreenshots.ps1) runs `RDPlex.Tests.exe --screenshots <folder>` ([`ScreenshotTour.cs`](../../tests/RDPlex.Tests/ScreenshotTour.cs)). It imports the data set into a new temporary folder through RDPlex's own JSON import, adds the favourites, recent connections and pinned saved views, and opens RDPlex's real window with a visible frame of 1280 × 800 on a display at 100 % (it refuses any other scale).
- **Data:** [`demo-profiles.json`](demo-profiles.json), an invented organisation: host names under `example.com`, `example.net` and `.test`, and addresses only from the documentation ranges 192.0.2.0/24, 198.51.100.0/24 and 203.0.113.0/24. No real host, account or password.
- **Runner:** the manual workflow [`rdcm-screenshots.yml`](../../.github/workflows/rdcm-screenshots.yml) on a GitHub-hosted Windows Server 2022 runner with the display at 1920 × 1080 and 100 %, run 50214539219 on 18 December 2026. The two Go to… pictures come from run 50624970065 on 20 December 2026, after Go to… gained **Check connection to selected connections**; that run's other pictures were unchanged. The dark overview, the dark failure recovery picture and the social preview come from run 50628231465 on 20 December 2026, after the title bar fix (C14); that run's other pictures were unchanged apart from the text caret in add-several-dark. The run checks that the main window's title bar is dark in each dark picture and light in each light picture.
- **What is captured:** RDPlex's own windows only (PrintWindow), a dialog composed over its main window at its real position. No remote desktop is shown: every connection is fictional, so each tab shows the state RDPlex really reached.
- [`docs/social-preview.png`](../social-preview.png) (1280 × 640) is composed by the run that made the dark overview.
