# Publishing RDPlex in the Microsoft Store

The steps only the owner can take, in order. Everything Partner Center asks for is ready in [store/](../store/README.md). The package, and why the Store version keeps its data in `%USERPROFILE%\.rdcm`, are explained in [TD-12](TECHNICAL-DECISIONS.md#td-12-microsoft-store-package-and-where-it-keeps-data). The GitHub MSI and ZIP releases carry on as before; the Store is an extra channel.

What the Store does for RDPlex: Microsoft signs the package, so Windows shows a known publisher and no unknown-publisher warning, and the Store installs updates. Registration and listing are free for an individual developer.

## 1. Create a free individual developer account

1. Go to <https://storedeveloper.microsoft.com> and choose to register as an **individual** developer, the free route.
2. Sign in with a **personal** Microsoft account (an Outlook.com or similar account, not a work or school account). Use one you'll keep: the app belongs to this account.
3. Verify your identity when asked: a photo of a government-issued ID and a selfie. Microsoft's verification partner checks them, which can take a while.
4. Set the publisher display name to **Ben Faghih**, the name shown on the Store page. The package carries the same name, and the two must match exactly.

## 2. Reserve the name

1. In Partner Center: **Apps and games > New product > MSIX or PWA app**.
2. Type `RDCM - Remote Connection Manager`, choose **Check availability**, then **Reserve product name**. If it's taken, try `RDCM Remote Connection Manager` (see [store/listing.md](../store/listing.md#product-name)). A reserved name lapses if no submission uses it within three months. Submission 1 (2.2.0) uses `RDCM - Remote Connection Manager`; the name `RDPlex` is reserved too, for 2.5.0 and later ([below](#submitting-250-under-the-name-rdplex)).
3. Open **Product management > Product identity** and copy three values. They're case-sensitive:
   - `Package/Identity/Name`, for example `12345BenFaghih.RDCM-RemoteConnectionManager`
   - `Package/Identity/Publisher`, for example `CN=ABCD1234-...`
   - `Package/Properties/PublisherDisplayName`, for example `Ben Faghih`
4. In GitHub: **Settings > Secrets and variables > Actions > Variables > New repository variable**, add them as `STORE_IDENTITY_NAME`, `STORE_PUBLISHER` and `STORE_PUBLISHER_DISPLAY_NAME`. They're not secrets: they're written into every package and shown by Windows.

If you reserved the second name, the display name in `installer/msix/AppxManifest.xml` has to change to match before the upload (a one-line pull request).

## 3. Build the upload package

1. In GitHub: **Actions > RDPlex Microsoft Store package (MSIX) > Run workflow**, on `main` (or on the release tag's commit).
2. When it finishes, download the artifact `RDPlex-<version>-msix-store-upload`. It holds `RDPlex-<version>-win-x64-store.msix` and its `.sha256` (both named `RDCM-<version>-...` up to 2.4.0). If the file name ends in `-preview.msix`, the variables from step 2 weren't picked up, and Partner Center will reject it.
3. The same run installs a test-signed copy on a disposable runner after the GitHub MSI, connects it to the runner's own Remote Desktop host, and checks the data copy, removal and reinstall. Its log should end with every MSIX check passed.

The package is unsigned on purpose: the Store signs it. You can't install it yourself, because Windows installs only signed packages.

## 4. Submit

In Partner Center, open the app and choose **Start your submission**. Work through each section:

1. **Pricing and availability:** as in [store/certification.md](../store/certification.md#pricing-and-availability) (free, all markets).
2. **Properties:** category, privacy policy URL, support and declarations, as in [store/certification.md](../store/certification.md#properties).
3. **Age ratings:** complete the questionnaire with the answers in [store/certification.md](../store/certification.md#age-rating-iarc-questionnaire).
4. **Packages:** upload the `.msix` from step 3. Partner Center checks its identity and version; the version must be higher than any earlier submission's.
5. **Store listings:** add **English (Australia)**, then paste each field from [store/listing.md](../store/listing.md) and upload the 10 screenshots from `store/screenshots/` (with their captions) and `store/logos/store-logo-300x300.png`. Leave **What's new in this version** blank this first time.
6. **Submission options:** paste the `runFullTrust` justification and the notes for certification from [store/certification.md](../store/certification.md#submission-options-and-restricted-capability).
7. **Submit to the Store.** Certification usually takes a few days. If it fails, the report says why; fix that and submit again.

## 5. After it's published

- **Store ID.** **Product management > Product identity** shows it: 12 characters, starting with `9`. Pass it on (for example in a GitHub issue or in `.autopilot/PLAN.md`). The README then gets the Store badge and link, made with Microsoft's badge maker (<https://apps.microsoft.com/badge>), and the launch posts get their Store link. The badge isn't added before the app is live. Done for Store ID `9NQ3HGJ5HB60` after the listing went live on 21 December 2026. The badge maker's page draws its snippet in the browser, so the README uses the HTML-only form from the same maker's source, Microsoft's [app-store-badge](https://github.com/microsoft/app-store-badge) project: Microsoft's hosted dark and light images, linked to the Store page without `?mode=direct` (which would download Microsoft's installer instead of opening the listing).
- **Store link:** `https://apps.microsoft.com/detail/<Store ID>`.
- Add `STORE_PRODUCT_ID` (the Store ID) as a repository variable too, if you want automatic submissions (below).

## Submitting 2.4.0 as an update

Skipped: 2.2.0 went live on 21 December 2026, after 2.5.0 was released, so the next Store update is 2.5.0 (next section).

2.2.0 was the first submission. Submit 2.4.0 only after 2.2.0 has passed certification and is live in the Store; until then, leave the 2.2.0 submission as it is, and leave [automatic submissions](#automatic-submissions-optional) unset. If 2.2.0 fails certification, fix what the report names first.

1. **Build the package from the release:** step 3 on the tag `v2.4.0`. The identity comes from the repository variables of step 2, so it matches the app in Partner Center, and only the version changes, to 2.4.0.0. Never change the identity to make an upload work.
2. **Update the submission.** In Partner Center, open the app and choose **Update** on its submission. Partner Center copies 2.2.0's answers and listing.
3. **Packages:** upload the 2.4.0 `.msix`. Partner Center checks that its identity matches and its version is higher than 2.2.0's.
4. **Store listings (English (Australia)):** paste the new **Short description**, **Description** and **Product features** from [store/listing.md](../store/listing.md), and the 2.4.0 text into **What's new in this version**. Replace the screenshots with the current `store/screenshots/` set and its captions.
5. **Submit to the Store.** Store users get 2.4.0 as an ordinary update, and their `.rdcm` folder stays as it is.

## Submitting 2.5.0 under the name RDPlex

2.5.0 renames the app RDPlex ([TD-14](TECHNICAL-DECISIONS.md#td-14-rename-to-rdplex-and-the-source-layout)). The name `RDPlex` is already reserved for this app in Partner Center. Only the name changes: the package identity (`BenFaghih.RDCM-RemoteConnectionManager` and its Publisher) and the Store ID, `9NQ3HGJ5HB60`, stay as they are, so Store users get 2.5.0 as an ordinary update and keep their `.rdcm` folder and Start pins. As for 2.4.0, submit it only once the earlier submission is live.

1. **Build the package from the release:** step 3 on the tag `v2.5.0`. The artifact `RDPlex-2.5.0-msix-store-upload` holds `RDPlex-2.5.0-win-x64-store.msix` and its `.sha256`. The package is named RDPlex; its identity still comes from the repository variables of step 2. Never change the identity to make an upload work.
2. **Update the submission.** In Partner Center, open the app and choose **Update** on its submission.
3. **Packages:** upload the 2.5.0 `.msix`. Partner Center checks that its identity matches, that its version is higher, and that its name, RDPlex, is one of the app's reserved names.
4. **Store listings (English (Australia)):** in **Product name**, choose **RDPlex** instead of `RDCM - Remote Connection Manager` (after the upload, Partner Center usually selects the package's name already). Paste the new **Short description**, **Description** and **Product features** from [store/listing.md](../store/listing.md), and the 2.5.0 text into **What's new in this version**. Replace the screenshots with the current `store/screenshots/` set and its captions. The repository moved to `github.com/behnamfaghih/RDPlex` (the old address redirects): on the **Properties** page, update the **Website**, **Support contact info** and **Privacy policy URL** to the addresses in [store/listing.md](../store/listing.md).
5. **Submit to the Store.** The listing and the app's name in Start change to RDPlex; nobody needs to reinstall.

**Status (22 December 2026):** the owner filled in this update in Partner Center with Claude chat and submitted it, and it is published: the Store page shows RDPlex 2.5.0. It holds the 2.5.0 package, the name RDPlex, the 2.5.0 What's new text with its closing sentence about what else is new since 2.2.0 ([store/listing.md](../store/listing.md#whats-new-in-this-version-release-notes)), the `runFullTrust` justification and the notes for certification from [store/certification.md](../store/certification.md#submission-options-and-restricted-capability), and the Properties URLs for `behnamfaghih/RDPlex`. The keywords, box art and tile icon were left as they were.

## Each release after that

1. Release as usual (the D1 gates and the GitHub release).
2. Build the package for the release (step 3), then **Update** the submission in Partner Center: upload the new package and paste the release notes, at most 1,500 characters and without links, into **What's new in this version**.
3. Or set up automatic submissions once, below.

**Security updates for .NET.** The Store package includes the .NET runtime, so a .NET security fix reaches Store users only through a new RDPlex package. Microsoft releases .NET servicing updates on Patch Tuesday, the second Tuesday of each month. When one of them fixes a security issue in the .NET 10 Desktop Runtime, release an RDPlex patch version so the next package carries it. The GitHub MSI uses the shared runtime that the user or Microsoft Update keeps current, so it doesn't need a new release for this.

## Automatic submissions (optional)

`.github/workflows/rdcm-store-submit.yml` submits each published GitHub release to the Store with the Microsoft Store Developer CLI (`msstore`). It does nothing until everything below exists, and it never makes the first submission: that one is always by hand (step 4).

1. **Associate Microsoft Entra ID with Partner Center** ([how](https://learn.microsoft.com/en-us/windows/apps/publish/partner-center/associate-existing-azure-ad-tenant-with-partner-center-account)): in **Account settings**, under **Tenants**, create a new tenant or associate an existing one. Microsoft's documentation doesn't say whether individual accounts can do this; if Partner Center doesn't offer it, keep submitting by hand.
2. **Add an Entra application** ([how](https://learn.microsoft.com/en-us/windows/apps/publish/partner-center/overview-users-groups-azure-ad-applications)): **Account settings > User management > Microsoft Entra applications > Add Microsoft Entra application**. Give it the **Manager** role. Open it and add a new key: note the client ID and the key (the client secret). The key is shown only once.
3. **Seller ID:** shown under **Account settings > Legal info**, on the **Developer** tab.
4. **GitHub secrets** (**Settings > Secrets and variables > Actions > Secrets**): `AZURE_AD_TENANT_ID`, `AZURE_AD_APPLICATION_CLIENT_ID`, `AZURE_AD_APPLICATION_SECRET` and `SELLER_ID`. **Variable:** `STORE_PRODUCT_ID`, beside the three identity variables from step 2.
5. Publish the next GitHub release, or run **Actions > RDPlex Microsoft Store submission (optional) > Run workflow** with its tag. The job builds the package from that tag, turns the CLI's usage data collection off, and submits. Add release notes in Partner Center if you want them. Prereleases are skipped. This workflow hasn't run end to end yet, because it needs your account: watch its first run, and if `msstore publish` fails, submit the package attached to the run by hand and open an issue with the log.

Keys expire. When the key does, add a new one and update `AZURE_AD_APPLICATION_SECRET`.

## Sources

Microsoft documentation, read 20 December 2026: [Open a developer account](https://learn.microsoft.com/en-us/windows/apps/publish/partner-center/open-a-developer-account), [Reserve your app's name](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msix/reserve-your-apps-name), [View app identity details](https://learn.microsoft.com/en-us/windows/apps/publish/view-app-identity-details), [App package requirements](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msix/app-package-requirements), [Store listing information](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msix/add-and-edit-store-listing-info), [Screenshots and images](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msix/screenshots-and-images), [Age ratings](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msix/age-ratings), [Microsoft Store Policies](https://learn.microsoft.com/en-us/windows/apps/publish/store-policies), [Microsoft Store Developer CLI](https://learn.microsoft.com/en-us/windows/apps/publish/msstore-dev-cli/overview).
