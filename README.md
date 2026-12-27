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
dotnet test MagiCloud.slnx
```
