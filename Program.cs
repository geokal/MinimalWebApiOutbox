using System;
using System.IO;
using System.Threading.RateLimiting;
using MinimalWebApiOutbox.Data;
using MinimalWebApiOutbox.Handlers;
using MinimalWebApiOutbox.Models;
using MinimalWebApiOutbox.Messages;
using MinimalWebApiOutbox.Consumers;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using OpenTelemetry;
using OpenTelemetry.Trace;
using Amazon;
using Amazon.S3;
using Amazon.S3.Model;
using MinimalWebApiOutbox.Endpoints;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();

// OpenTelemetry — tracing end-to-end across HTTP → outbox → consumer
// Configure OTEL_EXPORTER_OTLP_ENDPOINT=http://localhost:4317 to send traces to Aspire Dashboard
builder.Services.AddOpenTelemetry()
    .WithTracing(tracing =>
    {
        tracing.AddAspNetCoreInstrumentation();
        tracing.AddSource("MassTransit");
        tracing.AddConsoleExporter();
        tracing.AddOtlpExporter();
    });

// Health checks
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection") ?? "Host=localhost;Database=imagedb;Username=postgres;Password=mysecretpassword";
var rabbitMqUri = builder.Configuration.GetConnectionString("RabbitMq") ?? "amqp://guest:guest@localhost:5672";
var minioUrl = builder.Configuration["Minio:ServiceUrl"] ?? "http://localhost:9000";
var minioAccessKey = builder.Configuration["Minio:AccessKey"] ?? "minioadmin";
var minioSecretKey = builder.Configuration["Minio:SecretKey"] ?? "minioadmin";
builder.Services.AddHealthChecks()
    .AddNpgSql(_ => connectionString)
    .AddRabbitMQ(sp =>
    {
        var factory = new RabbitMQ.Client.ConnectionFactory { Uri = new Uri(rabbitMqUri) };
        return factory.CreateConnectionAsync().GetAwaiter().GetResult();
    })
    .AddS3(options =>
    {
        options.BucketName = "my-image-bucket";
        options.S3Config = new AmazonS3Config
        {
            ServiceURL = minioUrl,
            ForcePathStyle = true
        };
        options.Credentials = new Amazon.Runtime.BasicAWSCredentials(minioAccessKey, minioSecretKey);
    });

// Configure Entity Framework
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseNpgsql(connectionString));

// Configure MinIO/S3 client
builder.Services.AddSingleton<IAmazonS3>(sp =>
{
    var config = new AmazonS3Config
    {
        ServiceURL = builder.Configuration["Minio:ServiceUrl"] ?? "http://localhost:9000",
        ForcePathStyle = true // MinIO requires path-style URLs
    };
    
    var accessKey = builder.Configuration["Minio:AccessKey"] ?? "minioadmin";
    var secretKey = builder.Configuration["Minio:SecretKey"] ?? "minioadmin";
    
    return new AmazonS3Client(accessKey, secretKey, config);
});

// Configure MassTransit
builder.Services.AddMassTransit(x =>
{
    x.AddEntityFrameworkOutbox<AppDbContext>(o =>
    {
        o.DuplicateDetectionWindow = TimeSpan.FromSeconds(30);
    });
    
    x.AddConsumer<ResizeImageConsumer>();
    
    x.UsingRabbitMq((context, cfg) =>
    {
        cfg.Host(builder.Configuration.GetConnectionString("RabbitMq") ?? "amqp://guest:guest@localhost:5672");
        cfg.ConfigureEndpoints(context);
        cfg.ReceiveEndpoint("image-resize-queue", e =>
        {
            e.ConcurrentMessageLimit = 2; // Keep CPU core consumption safe

            // --- STEP 2: EXPONENTIAL BACKOFF RETRY POLICY ---
            e.UseMessageRetry(r => 
            {
                r.Exponential(
                    5,
                    TimeSpan.FromSeconds(2),
                    TimeSpan.FromSeconds(30),
                    TimeSpan.FromSeconds(2)
                );

                // Ignore errors where retrying won't change the outcome
                r.Ignore<InvalidOperationException>();
            });

            e.ConfigureConsumer<ResizeImageConsumer>(context);
        });
    });
});

// Register the MinIO bucket initializer as a hosted service
builder.Services.AddHostedService<MinioInitializer>();

// Rate limiting
var uploadPolicy = new FixedWindowRateLimiterOptions
{
    PermitLimit = 10,
    Window = TimeSpan.FromMinutes(1),
    QueueLimit = 0
};

var statusPolicy = new FixedWindowRateLimiterOptions
{
    PermitLimit = 60,
    Window = TimeSpan.FromMinutes(1),
    QueueLimit = 0
};

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("upload", context => RateLimitPartition.GetFixedWindowLimiter(
        partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        factory: _ => uploadPolicy));
    options.AddPolicy("status", context => RateLimitPartition.GetFixedWindowLimiter(
        partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        factory: _ => statusPolicy));
});

var app = builder.Build();

// Configure the HTTP request pipeline.
app.UseExceptionHandler();
app.UseRateLimiter();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseHttpsRedirection();

// Health check endpoint
app.MapHealthChecks("/health", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
{
    ResponseWriter = async (ctx, report) =>
    {
        ctx.Response.ContentType = "application/json";
        var json = System.Text.Json.JsonSerializer.Serialize(new
        {
            status = report.Status.ToString(),
            checks = report.Entries.Select(e => new
            {
                name = e.Key,
                status = e.Value.Status.ToString(),
                duration = e.Value.Duration.TotalMilliseconds
            })
        });
        await ctx.Response.WriteAsync(json);
    }
});

using (var scope = app.Services.CreateScope())
{
    var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    // Applies any missing migrations to your Postgres instance automatically on startup
    await dbContext.Database.MigrateAsync(); 
}

// Register endpoints from the Endpoints folder
app.MapImageEndpoints();

app.Run();

