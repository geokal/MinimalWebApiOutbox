# MinimalWebApiOutbox

Image resize API built with .NET 10 — upload images to MinIO, resize via SkiaSharp, track progress via PostgreSQL + MassTransit outbox + RabbitMQ.

## Architecture

```
Client ──POST──▶ /api/images/resize ──▶ MinIO (original)
                        │
                   Publish ResizeImageCommand
                        │
               ┌──RabbitMQ──┐
               │  (outbox)  │
               └─────┬──────┘
                     ▼
           ResizeImageConsumer
           ┌─────────────────────┐
           │ 1. Download from S3 │
           │ 2. Resize (SkiaSharp)│
           │ 3. Upload to S3     │
           │ 4. Update DB status │
           └─────────────────────┘

Client ──GET──▶ /api/images/status/{id} ──▶ pre-signed download URL
```

### Stack

| Component | Technology |
|-----------|-----------|
| Framework | .NET 10 (ASP.NET Core Minimal API) |
| Database | PostgreSQL 16 |
| Queue | RabbitMQ 3 via MassTransit |
| Storage | MinIO (S3-compatible) |
| Image Processing | SkiaSharp (MIT license) |
| Outbox Pattern | MassTransit Entity Framework Outbox |

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- [Docker Desktop](https://www.docker.com/products/docker-desktop/)

## Quick Start

```bash
# 1. Start infrastructure (PostgreSQL, RabbitMQ, MinIO)
docker-compose up -d

# 2. Launch the API
./run.ps1

# 3. Upload an image
curl -X POST http://localhost:5268/api/images/resize -F "file=@photo.jpg"

# 4. Check status (use the imageId from step 3)
curl http://localhost:5268/api/images/status/{imageId}
```

Or open `MinimalWebApiOutbox.http` in VS Code and use the **Send Request** links.

## Project Structure

```
MinimalWebApiOutbox/
├── Consumers/          # MassTransit message consumers
│   └── ResizeImageConsumer.cs
├── Data/               # EF Core DbContext and configuration
│   └── AppDbContext.cs
├── Endpoints/          # Minimal API endpoint definitions
│   └── ImageEndpoints.cs
├── Handlers/           # ASP.NET Core middleware
│   └── GlobalExceptionHandler.cs
├── Messages/           # MassTransit message contracts
│   └── ResizeImageCommand.cs
├── Models/             # Entity Framework domain models
│   └── ImageJob.cs
├── Properties/         # Launch settings
├── Program.cs          # Application entry point
├── MinioInitializer.cs # Auto-creates MinIO bucket on startup
├── docker-compose.yml  # Infrastructure orchestration
├── appsettings.json           # Shared configuration
├── appsettings.Development.json # Local secrets (gitignored)
├── run.ps1             # Dev launcher (reads .env)
└── .env                # Local secrets (gitignored)
```

## Configuration

Copy the template files and fill in your values:

```bash
cp .env.example .env
cp appsettings.Development.example.json appsettings.Development.json
```

### `appsettings.Development.json`

| Key | Description | Default |
|-----|-------------|---------|
| `ConnectionStrings:DefaultConnection` | PostgreSQL connection string | — |
| `Minio:ServiceUrl` | MinIO S3 endpoint | `http://localhost:9000` |
| `Minio:AccessKey` | MinIO access key | — |
| `Minio:SecretKey` | MinIO secret key | — |

### Environment Variables (`.env`)

| Variable | Used By | Description |
|----------|---------|-------------|
| `POSTGRES_USER` | docker-compose | PostgreSQL user |
| `POSTGRES_PASSWORD` | docker-compose | PostgreSQL password |
| `POSTGRES_DB` | docker-compose | PostgreSQL database name |
| `MINIO_ROOT_USER` | docker-compose, run.ps1 | MinIO admin user |
| `MINIO_ROOT_PASSWORD` | docker-compose, run.ps1 | MinIO admin password |

> `run.ps1` reads `.env` and maps values to .NET config keys. Secrets are never committed.

## API Reference

### `POST /api/images/resize`

Upload an image file. Returns `202 Accepted` with the job ID for polling.

**Request:** `multipart/form-data`
| Field | Type | Description |
|-------|------|-------------|
| `file` | File | Image to resize (jpg, png, etc.) |

**Response:** `202 Accepted`
```json
{
  "id": "a1b2c3d4-...",
  "status": "Processing"
}
```

### `GET /api/images/status/{id}`

Poll for job completion. Returns a pre-signed download URL when done.

**Response (processing):**
```json
{
  "id": "a1b2c3d4-...",
  "status": "Processing"
}
```

**Response (completed):**
```json
{
  "id": "a1b2c3d4-...",
  "status": "Completed",
  "downloadUrl": "http://localhost:9000/..."
}
```

## Error Handling

Exceptions are caught by `GlobalExceptionHandler` and returned as structured JSON:

| Scenario | HTTP Status |
|----------|-------------|
| MinIO / S3 connection failure | `503 Service Unavailable` |
| PostgreSQL connection failure | `503 Service Unavailable` |
| Generic infrastructure error | `500 Internal Server Error` |

## Development

```bash
# Build
dotnet build

# Run tests (when added)
dotnet test

# Stop infrastructure
docker-compose down
```
