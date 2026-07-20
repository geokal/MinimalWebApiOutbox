using System;
using System.IO;
using MinimalWebApiOutbox.Data;
using MinimalWebApiOutbox.Handlers;
using MinimalWebApiOutbox.Models;
using MinimalWebApiOutbox.Messages;
using MinimalWebApiOutbox.Consumers;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Amazon.S3;
using Amazon.S3.Model;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();

// Configure Entity Framework
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection") ?? "Host=localhost;Database=imagedb;Username=postgres;Password=mysecretpassword";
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

var app = builder.Build();

// Configure the HTTP request pipeline.
app.UseExceptionHandler();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseHttpsRedirection();

using (var scope = app.Services.CreateScope())
{
    var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    // Applies any missing migrations to your Postgres instance automatically on startup
    await dbContext.Database.MigrateAsync(); 
}

// Register endpoints from the Endpoints folder
app.MapImageEndpoints();

app.Run();

