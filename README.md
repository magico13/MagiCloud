# MagiCloud

Personal "cloud" file storage, built with .NET 10 Blazor Server. Files are
stored on disk with metadata in SQLite (FTS5 full-text search), and text is
extracted asynchronously by the companion **Goggles** service so files can be
searched by content.

## Features

- File and folder management with trash/restore, public links, and downloads
- Full-text search over extracted file text (SQLite FTS5)
- AI chat assistant that can search your files, read their text, and view images
- Admin page for the first registered user: registration toggle, service
  health, re-processing, processing queue, and per-user storage stats
- Dark mode toggle (persisted per browser)
- Email/password accounts with email confirmation

## Architecture

| Project | Description |
|---|---|
| `MagiCloud` | Blazor Server web app (ASP.NET Core Identity, Blazorise) |
| `Goggles` / `GogglesApi` | Text-extraction service: OCR (LLM, Azure, or Tesseract), PDF, and audio transcription |
| `MagiCommon` | Shared models and interfaces |
| `Tests/` | xUnit test suites |

Goggles OCR engines are selected by priority from configuration: an LLM
endpoint (e.g. a local llama.cpp server) can do OCR and produce Markdown,
falling back to Azure Document Intelligence or Tesseract. Audio transcription
runs through a separate Whisper sidecar.

## Running locally

```sh
dotnet run --project MagiCloud
```

The app listens on http://localhost:8001. Register the first account — it
becomes the admin. Point `ExtractionSettings:GogglesAPIEndpoints` at a running
Goggles instance for text extraction.

## Deployment

Production runs via Docker Compose (`magicloud` + `goggles` + `whisper`
services), built and pushed by GitHub Actions on pushes to `main`.

`compose.yml` holds no secrets. Host paths, ports, and credentials are read
from a `.env` file next to it:

```sh
cp .env.example .env    # then fill in real values
docker compose up -d
```

`.env` is gitignored, and `.dockerignore` keeps it out of the built image.
Every variable has a default in `compose.yml` except `MAGICLOUD_DATA_DIR` and
`MAGICLOUD_IDENTITY_DIR`, which are required — Compose refuses to start without
them, so database files never land in an unintended location.

What lives where on the host:

| Variable | Mounted at | Contents |
|---|---|---|
| `MAGICLOUD_DATA_DIR` | `/app/data` | uploads and `storage.db` |
| `MAGICLOUD_IDENTITY_DIR` | `/app/identity` | `identity.db` and Data Protection keys |
| `WHISPER_CACHE_DIR` | `/root/.cache` in whisper | downloaded ASR models |

Identity is kept out of the data directory so the two databases can be backed
up independently.

Services start in dependency order — `whisper` → `goggles` → `magicloud` — with
each one gated on the previous service's health check. `magicloud` reports
healthy once `/api/` shows both `MagiCloud` and `Storage` operational.

`appsettings.Production.json` pins Kestrel to `0.0.0.0:8001`, so
`ASPNETCORE_URLS` is ignored when running under that environment.

## Tests

```sh
dotnet test MagiCloud.slnx --filter "FullyQualifiedName!~MagiCloud.Tests.E2E"
```

### End-to-end tests

`Tests/MagiCloud.Tests.E2E` starts the real app as a child process against
throwaway SQLite databases in a temp directory, then drives it through a browser:
registering a user, confirming the email, signing in, generating an encryption
key, creating folders, uploading files and sharing them. It treats MagiCloud as a
black box — there is no project reference on the app — so build it first:

```sh
dotnet build MagiCloud/MagiCloud.csproj

# First run only: downloads the browser that gets driven.
pwsh Tests/MagiCloud.Tests.E2E/bin/Debug/net10.0/playwright.ps1 install chromium

dotnet test Tests/MagiCloud.Tests.E2E
```

Without PowerShell, the node driver that ships inside the Playwright package
does the same thing — run `cli.js` from
`Tests/MagiCloud.Tests.E2E/bin/Debug/net10.0/.playwright/package` with the
`node` binary from the matching `.playwright/node/<platform>` folder.

Set `MAGICLOUD_E2E_WATCH=1` to run with a visible browser at a readable pace,
which is the quickest way to see what the suite is clicking.

The app runs in the `Development` environment on a free port; outside
`Development` it does not serve static web assets, so no page would be
interactive. No SendGrid key is configured, which makes the Identity UI print
the confirmation link instead of sending mail. Set `MAGICLOUD_E2E_KEEP_DATA=1`
to keep the app's data directory (and its `app.log`) afterwards, which is the
quickest way to see what an upload actually stored.
