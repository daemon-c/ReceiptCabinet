# Receipt Cabinet 0.2.0

A local-first desktop document filing application for Windows, with a cross-platform
Avalonia interface that can run on macOS or Linux for development. Receipt Cabinet
does not send documents to a service, upload images, or use a remote AI model.

## Quick start on Windows 10/11 (64-bit Intel/AMD)

1. Extract the entire **ReceiptCabinet-Windows-x64.zip** to a folder. Keep the files
   together. Open `ReceiptCabinet.exe` inside the `app` folder. The bundled .NET
   runtime means you do not need to install .NET separately.
2. Install **Tesseract OCR 5.x** for Windows from a trusted distribution (the
   UB Mannheim Windows builds are commonly used). Install English language data.
   The application recognizes the usual location:
   `C:\Program Files\Tesseract-OCR\tesseract.exe`.
3. Open Settings → Check OCR installation. If necessary, browse to
   `tesseract.exe`; click Save settings.
4. Choose a destination folder on the desired hard drive. The default is
   Documents/Receipt Cabinet. Use a folder that the Windows user owns.
5. Connect and install the scanner's Windows WIA-compatible driver. Refresh
   scanners, select the scanner, pick Flatbed / Feeder / Duplex as appropriate,
   and start scanning. **Direct scanning is experimental until tested on the
   actual hardware.** If WIA does not expose the scanner or source mode, scan with
   the manufacturer's program and import the resulting images instead.
6. Alternatively, choose images or a folder of images. Files are processed
   in natural filename order (page-1, page-2, page-10). Import supports
   non-animated PNG, JPEG, BMP and WebP.
7. Inspect proposed groups. Select a page and split before it, or merge with
   the next group. Open any source image to verify the OCR and make corrections.
8. Choose File all documents. Any group flagged for review goes to Needs Review,
   where metadata can be corrected and the PDF moved to its permanent location.
   The app never deletes the preserved source scans.

This is an unsigned development build (not a signed MSI installer). Windows may
show an unknown-publisher / SmartScreen message. Only run a copy you obtained
from and trust your developer. Do not disable system-wide security settings.

## Build and run from your Mac

Install the .NET 8 SDK (Apple Silicon or Intel, as applicable) and Tesseract:
```bash
brew install tesseract
dotnet restore
dotnet run --project src/ReceiptCabinet.App
```
Use Visual Studio Code, Rider, or your preferred .NET editor. Direct WIA hardware
access is disabled on macOS; folder/image intake lets you exercise the same OCR,
grouping, metadata, PDF and SQLite functionality. Build the Windows bundle from
your Mac:
```bash
dotnet publish src/ReceiptCabinet.App -c Release -r win-x64 --self-contained true -o artifacts/windows-x64/app
```
Copy the whole published directory, not just the executable. Do not use trimming
or single-file publishing without testing Avalonia and SQLite. For ARM64 Windows,
produce and validate a separate win-arm64 build.

## Folder layout

```text
Receipt Cabinet/
├── 2026/
│   ├── Receipts/Walmart/2026-12-25_Walmart_26.13_<unique>.pdf
│   └── Invoices/Northwind Supplies/2026-12-24_Northwind Supplies_55.00_<unique>.pdf
├── Undated/                    # If a date was not identified or entered
├── Needs Review/               # PDFs awaiting user review
├── Source Scans/               # Preserved copies of every original
│   └── <timestamp>-<id>/
├── Scanner Intake/             # Captured images retained if scan/OCR fails
└── _Index/cabinet.sqlite       # Search, metadata and review status
```
The app uses a local SQLite index and normal PDFs; the files can be opened in
Explorer without the program. Unknown dates are not fabricated. Names are
sanitized and unique identifiers prevent overwrites. An archive is one unit:
back up the entire folder (including _Index and Source Scans) with the app closed.
Changing the Settings folder opens another archive, not a migration. Don't
manually move indexed PDFs while using the application; the index tracks paths.
Settings are stored in the user's local application data directory, separately
from the archive.

## Document detection

* A near-white image with no OCR text is treated as a separator and kept in
  Source Scans (not included in a proposed PDF). Avoid using faint/meaningful
  blank-looking pages as separators. If a page is omitted, re-import its original
  alongside the relevant pages, or disable the separator by making a clear note
  on the original scan before re-importing.
* Page X of Y is used to recognize continuation pages and document starts.
* A previous receipt total and a new receipt/sender can suggest a new document.
* Other boundaries remain grouped and flagged where uncertain.
* A deterministic rules engine looks for receipt/invoice/medical/utility/tax/
  banking/insurance/correspondence keywords, sender names, US-format dates
  and a recognized total. It is not a calibrated AI confidence model.
* The user confirms proposed document groups before filing. Split/merge
  recalculates the extracted metadata. Unknown metadata or likely bad groupings
  go to review. A review approval updates metadata and moves the PDF.

OCR is always local. Tesseract writes a PDF with the page image and invisible
text layer; PDFsharp merges those PDFs, preserving their text. No original
images are altered. OCR uses a temporary working directory; pending work is
removed on normal close, cancellation or successful filing, but a crash may
leave temporary files in the system temp ReceiptCabinet folder. The current input scope is images, not existing PDFs,
multipage TIFF or office files. There is EXIF orientation handling but no
advanced deskew, barcode detection or handwriting model. Tesseract accuracy is
dependent on scan quality; verify amounts and dates before relying on them.

## Source structure

- `src/ReceiptCabinet.Core` — settings, OCR, page grouping, metadata, archive.
- `src/ReceiptCabinet.App` — Avalonia desktop UI and Windows WIA adapter.
- `src/ReceiptCabinet.App/Scripts/Wia.ps1` — Windows scanner enumeration and transfer.
- `tests/ReceiptCabinet.Tests` — unit and end-to-end pipeline checks.
- `tests/ReceiptCabinet.UiTests` — Avalonia headless navigation smoke test.
- `tests/fixtures` — five synthetic image fixtures (no personal information).

## Tests

From the project root, with Tesseract installed:
```bash
dotnet run --project tests/ReceiptCabinet.Tests -- tests/fixtures
dotnet run --project tests/ReceiptCabinet.UiTests
```
The OCR test verifies blank-page separation, metadata, numbered multi-page
documents, original preservation, PDF merging, index search and review
approval. It creates a temporary archive and removes it afterwards.

## GitHub updates and bug reporting (v0.2.0)

### Set up the developer's GitHub repository

Create a **public** repository named e.g. `receipt-cabinet` (or use an existing
public repository you control). The project source is safe to publish after you
review it: sample scans are synthetic. Never commit your friend's documents,
archive, settings, email credentials, or diagnostics. The release package does not
include them.

From the extracted project root:

```bash
git init
git add .
git commit -m "Receipt Cabinet v0.2.0"
git branch -M main
git remote add origin git@github.com:daemon-c/ReceiptCabinet.git
git push -u origin main
```

The included `.github/workflows/regression.yml` runs regression tests on Linux
and Windows for pushes and pull requests. The Linux job runs actual Tesseract on
synthetic images; Windows checks the deterministic logic and headless interface.
No physical scanner is used by CI. Use GitHub branch protection if available to
require the regression job before merging.

Optional: in repository Settings > Secrets and variables > Actions > Variables,
create `RECEIPT_CABINET_SUPPORT_EMAIL` with the support address. This address
becomes a public part of future release downloads. Do not store SMTP passwords,
API keys or personal tokens in source code. The release workflow sets the
repository automatically in new packages.

To publish a stable release, set the three-part version in
`Directory.Build.props`, commit and push it, then tag that commit:

```bash
git tag v0.2.0
git push origin v0.2.0
```

The tag must exactly match the version. The workflow runs both regression jobs,
builds Windows x64, packages the application and creates a stable GitHub Release
containing `ReceiptCabinet-Windows-x64.zip` and its SHA-256 file. For future
releases, increment the version (e.g. 0.2.1), commit, and tag the new version.
No machine-specific secrets are needed; the workflow uses the repository's
automatic GITHUB_TOKEN with write access only for the release job. The developer
must ensure GitHub Actions and release creation are enabled.

Manual release alternative: run the packaging script in PowerShell 7:
```powershell
./scripts/package-windows.ps1 -Repository "daemon-c/ReceiptCabinet" -SupportEmail "support@example.com"
```
Upload the resulting ZIP to a published GitHub Release with matching tag (and
the SHA-256 file for independent verification). A private repo is not supported:
the installed app makes unauthenticated requests instead of storing secrets.
Use a private source repo plus a separate public release-only repo if you want
to keep your code private; upload only reviewed binaries to the release repo.

### Configure a Windows installation

The existing v0.1.0 does not have an update checker, so install the v0.2.0 ZIP
manually once. In Settings, under Updates & support, enter your public GitHub
repository as owner/repository and the support email. Press Save settings.
Startup checks are opt-in and perform a GitHub metadata request only.

Help & updates > Check for updates compares stable numeric release versions.
When a compatible Windows x64 ZIP with a GitHub SHA-256 digest is available,
Install & restart downloads it, verifies size and digest, rejects unsafe ZIP
entries, and installs the app into a fresh local version directory at
`%LOCALAPPDATA%/ReceiptCabinet/Versions`. It creates a Receipt Cabinet Start
menu shortcut to the new executable, then opens it. Finish or discard any
pending scan batch first. If an update has no digest or package, the app offers
the release page instead. It never silently downloads or installs an update.

Use the Start menu shortcut after updating. The previous application remains
intact: close the app and launch the preceding executable if needed. The
archive and settings stay in their original locations. Keep regular backups.
The SHA-256 check detects corruption and checks the published GitHub asset;
it is not a developer code signature. Restrict release publishing to trusted
accounts, enable MFA, and consider code signing before wider deployment.
Never configure an update repository you do not trust. Remote update installation
and shortcut creation require final Windows acceptance testing.

### Report a problem

Open Help & updates, describe what happened and optionally enable technical
details. Preview and edit the report. It contains your own text and version;
optional technical information includes OS/version, architecture, selected scan
mode/DPI, and up to five recent controlled error codes. The app stores at most
12 such events locally; no raw exception messages, file paths, scanner device
names, OCR content, images, or archive data are recorded. Clear saved diagnostics
removes the local log. User-entered descriptions can contain private data, so
review them before sending.

Open email draft uses the configured email and the default mail client; it does
not automatically send anything. If the user has no desktop mail client, Copy
report allows pasting into webmail. No SMTP account, server, or passwords are
needed. No background uploads of receipts are added.

## Known limitations and next steps

- WIA is the first Windows adapter. TWAIN-only scanners are not yet supported.
  Driver-specific ADF, duplex, resolution and paper sizes require physical
  testing. WIA feeder mode stops after 200 transfer attempts for safety.
  Cancellation stops the scanner process and preserves captured files if possible.
- OCR's first version is image-only. Existing scanned PDFs / multi-page TIFF
  import, OCR language training, preprocessing and better page boundary models
  are future work.
- Rules can misclassify or extract incorrect metadata; review before confirming.
- Review corrections can change metadata and location; changing page membership
  is performed in the pre-filing batch screen, not after filing. Original
  scans are kept for recovery/reprocessing.
- No duplicate-document detection, encrypted vault, automatic backup service,
  or code signing. Updates are user-approved, not unattended. The archive may contain private financial
  data; restrict access and use OS-level disk encryption where appropriate.
- Windows x64 build is cross-compiled; Windows launch, a real scanner and
  deployment need final acceptance testing on the intended machine.
