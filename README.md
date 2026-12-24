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

## Tests

```sh
dotnet test MagiCloud.slnx
```
