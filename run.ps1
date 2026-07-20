# run.ps1 — Reads .env, sets .NET config variables, starts the API
# Secrets stay in .env (already in .gitignore) — never committed.

$envFile = Join-Path $PSScriptRoot ".env"
if (-not (Test-Path $envFile)) {
    Write-Error ".env not found. Copy .env.example to .env and fill in your secrets."
    exit 1
}

# Parse .env into a hashtable
$vars = @{}
Get-Content $envFile | ForEach-Object {
    if ($_ -match '^\s*([^#=]+)=(.*)\s*$') {
        $vars[$matches[1].Trim()] = $matches[2].Trim()
    }
}

# Map .env keys to .NET configuration keys (__ maps to : in config)
[Environment]::SetEnvironmentVariable("ConnectionStrings__DefaultConnection",
    "Host=localhost;Database=$($vars['POSTGRES_DB']);Username=$($vars['POSTGRES_USER']);Password=$($vars['POSTGRES_PASSWORD'])")

[Environment]::SetEnvironmentVariable("Minio__AccessKey", $vars['MINIO_ROOT_USER'])
[Environment]::SetEnvironmentVariable("Minio__SecretKey", $vars['MINIO_ROOT_PASSWORD'])

# OpenTelemetry — export traces to Aspire Dashboard (start with: docker compose up -d)
[Environment]::SetEnvironmentVariable("OTEL_EXPORTER_OTLP_ENDPOINT", "http://localhost:4317")
[Environment]::SetEnvironmentVariable("OTEL_SERVICE_NAME", "MinimalWebApiOutbox")

Write-Host "Starting MinimalWebApiOutbox..." -ForegroundColor Green
dotnet run --project $PSScriptRoot
