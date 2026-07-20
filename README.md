# MinimalWebApiOutbox

Image resize API built with .NET 10 — upload images to MinIO, resize via SkiaSharp, track progress via PostgreSQL + MassTransit outbox + RabbitMQ. Observability via OpenTelemetry + Aspire Dashboard.

## Architecture

```
Client ──POST──▶ /api/images/resize ──▶ MinIO (original)
                        │
                   Publish ResizeImageCommand
                   (EF Core outbox)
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

                ┌──────────────────┐
                │  Aspire Dashboard│  ◀── OTLP traces
                │  localhost:18888 │
                └──────────────────┘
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
| Observability | OpenTelemetry → Aspire Dashboard |
| Rate Limiting | ASP.NET Core built-in (fixed window) |

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- [Docker Desktop](https://www.docker.com/products/docker-desktop/)

## Quick Start

```bash
# 1. Start infrastructure (PostgreSQL, RabbitMQ, MinIO, Aspire Dashboard)
docker-compose up -d

# 2. Launch the API (traces auto-stream to Aspire Dashboard)
./run.ps1

# 3. Upload an image
curl -X POST http://localhost:5268/api/images/resize -F "file=@photo.jpg"

# 4. Check status (use the imageId from step 3)
curl http://localhost:5268/api/images/status/{imageId}

# 5. Open Aspire Dashboard
# http://localhost:18888
```

Or open `MinimalWebApiOutbox.http` in VS Code and use the **Send Request** links.

## Features

| Feature | Description |
|---------|-------------|
| ✅ File validation | Extension check, 10 MB size limit, magic bytes verification (JPEG/PNG/WEBP) |
| ✅ Outbox pattern | Reliable message delivery via MassTransit EF Core outbox |
| ✅ Exponential retry | 5 retries (2s–30s) with backoff |
| ✅ Health checks | `GET /health` — PostgreSQL, RabbitMQ, MinIO status |
| ✅ Rate limiting | 10 req/min upload, 60 req/min status polling |
| ✅ OpenTelemetry | Traces across HTTP → outbox → consumer → S3/DB |
| ✅ Aspire Dashboard | Real-time trace viewer at `http://localhost:18888` |
| ✅ S3 orphan cleanup | Uploaded file deleted if DB save fails |
| ✅ Configurable expiry | Pre-signed URL lifetime via `appsettings.json` |
| ✅ Failure event | `ImageResizeFailed` message on consumer error |
| ✅ Typed DTOs | Documented response models with timestamps |

## Project Structure

```
MinimalWebApiOutbox/
├── Consumers/              # MassTransit message consumers
│   └── ResizeImageConsumer.cs
├── Data/                   # EF Core DbContext and configuration
│   └── AppDbContext.cs
├── Endpoints/              # Minimal API endpoint definitions
│   └── ImageEndpoints.cs
├── Handlers/               # ASP.NET Core middleware
│   └── GlobalExceptionHandler.cs
├── Messages/               # MassTransit message contracts
│   ├── ResizeImageCommand.cs
│   └── ImageResizeFailed.cs
├── Models/                 # Domain models and DTOs
│   ├── ImageJob.cs
│   └── Dtos/ImageResponses.cs
├── Properties/             # Launch settings
├── Program.cs              # Application entry point
├── MinioInitializer.cs     # Auto-creates MinIO bucket on startup
├── docker-compose.yml      # Infrastructure orchestration
├── appsettings.json        # Shared configuration
├── appsettings.Development.json  # Local secrets (gitignored)
├── run.ps1                 # Dev launcher (reads .env)
└── .env                    # Local secrets (gitignored)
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
| `Minio:PreSignedUrlExpiryMinutes` | Pre-signed URL lifetime | `30` |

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

**Rate limit:** 10 requests per minute per IP

**Request:** `multipart/form-data`
| Field | Type | Description |
|-------|------|-------------|
| `file` | File | Image to resize (jpg, jpeg, png, webp; max 10 MB) |

**Response:** `202 Accepted`
```json
{
  "id": "a1b2c3d4-...",
  "status": "Processing"
}
```

### `GET /api/images/status/{id}`

Poll for job completion. Returns a pre-signed download URL when done.

**Rate limit:** 60 requests per minute per IP

**Response (processing):**
```json
{
  "id": "a1b2c3d4-...",
  "status": "Processing",
  "createdAt": "2026-07-20T12:00:00Z",
  "updatedAt": null
}
```

**Response (completed):**
```json
{
  "id": "a1b2c3d4-...",
  "status": "Completed",
  "downloadUrl": "http://localhost:9000/...",
  "createdAt": "2026-07-20T12:00:00Z",
  "updatedAt": "2026-07-20T12:00:05Z"
}
```

**Response (failed):**
```json
{
  "id": "a1b2c3d4-...",
  "status": "Failed",
  "createdAt": "2026-07-20T12:00:00Z",
  "updatedAt": "2026-07-20T12:00:05Z"
}
```

### `GET /health`

Returns the status of all infrastructure dependencies.

```json
{
  "status": "Healthy",
  "checks": [
    { "name": "npgsql", "status": "Healthy", "duration": 5.2 },
    { "name": "rabbitmq", "status": "Healthy", "duration": 12.1 },
    { "name": "aws s3", "status": "Healthy", "duration": 8.7 }
  ]
}
```

## Observability

OpenTelemetry traces flow from HTTP requests through the MassTransit outbox into the consumer:

```
HTTP POST ──▶ MassTransit outbox ──▶ RabbitMQ ──▶ Consumer ──▶ S3 + DB
     │                │                    │            │
     └────────────────┴────────────────────┴────────────┘
                         │
                   OTLP Exporter
                         │
                   Aspire Dashboard (http://localhost:18888)
```

Start the dashboard with `docker-compose up -d`, then open `http://localhost:18888` to see traces, metrics, and logs.

## Error Handling

Exceptions are caught by `GlobalExceptionHandler` and returned as structured JSON:

| Scenario | HTTP Status |
|----------|-------------|
| File validation (size, type, magic bytes) | `400 Bad Request` |
| MinIO / S3 connection failure | `503 Service Unavailable` |
| PostgreSQL connection failure | `503 Service Unavailable` |
| Rate limit exceeded | `429 Too Many Requests` |
| Generic infrastructure error | `500 Internal Server Error` |

## Development

```bash
# Build
dotnet build

# Start infrastructure
docker-compose up -d

# Run with OpenTelemetry tracing
./run.ps1

# Stop infrastructure
docker-compose down
```

## Design Decisions

### Why MassTransit + RabbitMQ over a Channel + BackgroundService?
A `Channel<ResizeImageCommand>` + `BackgroundService` would be simpler — no RabbitMQ, no outbox tables, no extra container. But the trade-offs are significant:

| Concern | Channel + BgService | MassTransit + Outbox (current) |
|---|---|---|
| Crash recovery | ❌ All in-flight messages lost on process kill | ✅ Outbox persists, redelivers on restart |
| Multi-instance scaling | ❌ Single process only | ✅ Multiple instances consume from same queue |
| Retry with backoff | ❌ Must implement manually | ✅ Built-in `UseMessageRetry` with exponential |
| Dead-letter queue | ❌ Failed items pile up in memory | ✅ Configurable DLQ via RabbitMQ |
| Observability | ❌ No built-in tooling | ✅ OpenTelemetry + Aspire Dashboard traces |

**Bottom line**: Channel is adequate for single-instance demos where message loss is acceptable. The current stack is warranted when durability, scale, or observability matter.

### Why the outbox pattern instead of dual writes?
Without an outbox, you'd write to PostgreSQL and publish to RabbitMQ in two separate operations. If the publish fails after the DB write succeeds, you have an orphaned job that never processes. The outbox stores the message in the same SQL transaction as the job, then a background process delivers it reliably.

### Why SkiaSharp over ImageSharp?
ImageSharp requires a paid license for commercial use (starting at $1,450/year). SkiaSharp is MIT-licensed, cross-platform, and maintained by the .NET Foundation. Both have comparable APIs and performance for basic resize operations.

### Why MinIO instead of a real S3 bucket?
MinIO is S3-compatible, runs in Docker, and needs no AWS account. The code uses the AWS SDK (`AWSSDK.S3`) throughout — swapping to AWS S3 is a single config change (`ServiceUrl`, credentials). No code changes needed.

### Why fixed-window rate limiting over sliding window or token bucket?
Fixed-window is the simplest policy with the least memory overhead. 10 req/min on uploads gives legitimate users enough throughput while preventing abuse. The status endpoint gets 60 req/min for polling. These limits are coarse guards — tune via `Program.cs` if needed.

### Why console + OTLP OpenTelemetry exporters?
The console exporter gives instant feedback in the terminal during development. The OTLP exporter sends to the Aspire Dashboard for rich trace visualization. Both run simultaneously — no config switching needed. In production you'd swap the console exporter for a production-grade backend (Honeycomb, Datadog, Grafana Tempo, etc.).

### Why separate Endpoints folder instead of inline routes?
Inline routes in `Program.cs` work fine for a dozen endpoints. Beyond that, a dedicated `Endpoints/` folder with extension methods keeps `Program.cs` readable and allows per-endpoint unit testing via `IEndpointRouteBuilder`.

### Why IDbContextFactory in the consumer but direct DbContext in endpoints?
MassTransit consumers run on background threads outside an HTTP request scope. `IDbContextFactory` creates scoped contexts manually, preventing captive dependency issues. Endpoints run within an HTTP scope, so direct `AppDbContext` injection is correct (scoped lifetime matches the request).