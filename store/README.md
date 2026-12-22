# Microsoft Store listing material

Everything Partner Center asks for, ready to paste or upload. The steps are in [docs/STORE-SUBMISSION.md](../docs/STORE-SUBMISSION.md); the package and its data folder are explained in [TD-12](../docs/TECHNICAL-DECISIONS.md#td-12-microsoft-store-package-and-where-it-keeps-data).

| File | What it's for |
|---|---|
| [listing.md](listing.md) | Store listing (English, Australia): name, short and full description, release notes, features, search terms, screenshot captions, support and website links |
| [certification.md](certification.md) | Pricing, properties, category, age rating answers, the `runFullTrust` justification and notes for certification |
| [privacy-policy.md](privacy-policy.md) | The privacy policy the listing links to: RDPlex collects nothing and has no telemetry |
| `screenshots/` | 10 desktop screenshots, 1600 × 900 PNG, in upload order (see the table in listing.md) |
| `logos/` | `store-logo-300x300.png` for the 1:1 app tile icon; box and poster art, optional for apps |

## Where the pictures come from

- **Screenshots:** the README screenshot tour at the Store size: **Actions > RDPlex screenshots (manual) > Run workflow**, size **store** (`rdcm-screenshots.yml`, `New-RdcmScreenshots.ps1 -Store`, `RDPlex.Tests --store-screenshots`). It runs on a disposable GitHub-hosted runner at 100 % scale with the fictional demo data set (`docs/screenshots/demo-profiles.json`) and captures RDPlex's own window only, never a remote desktop. The run produces 20 pictures (10 surfaces, dark and light); 10 are kept here. Run 50580997901 made the current set.
- **Logos:** `.github/scripts/New-RdcmStoreImages.ps1 -StoreDir store/logos` redraws the shapes of `Assets/RDCM.ico` at each size and fails if the drawing drifts from the icon. The package's own tile and Start menu images come from the same script when the package is built.

Regenerate both before each Store update that changes what a screenshot shows, as for the README.
