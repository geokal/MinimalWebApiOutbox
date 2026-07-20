using System;
using System.IO;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using MinimalWebApiOutbox.Data;
using MinimalWebApiOutbox.Models;
using MinimalWebApiOutbox.Messages;
using Amazon.S3;
using Amazon.S3.Model;
using MassTransit;

public static class ImageEndpoints
{
    public static void MapImageEndpoints(this IEndpointRouteBuilder app)
    {
        // Define constants
        const string BucketName = "my-image-bucket";
        const long MaxFileSize = 10 * 1024 * 1024; // 10 MB
        var allowedExtensions = new[] { ".jpg", ".jpeg", ".png", ".webp" };

        // 1. ENDPOINT: Upload Image straight to MinIO Bucket
        app.MapPost("/api/images/resize", async (
            [FromForm] IFormFile? file, 
            IAmazonS3 minioClient,
            IPublishEndpoint publishEndpoint,
            AppDbContext dbContext,
            CancellationToken cancellationToken) =>
        {
            // Validate file
            if (file is null || file.Length == 0)
                return Results.BadRequest(new { error = "No file provided." });

            if (file.Length > MaxFileSize)
                return Results.BadRequest(new { error = $"File exceeds maximum size of {MaxFileSize / 1024 / 1024} MB." });

            var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
            if (!allowedExtensions.Contains(ext))
                return Results.BadRequest(new { error = $"File type '{ext}' is not allowed. Allowed: {string.Join(", ", allowedExtensions)}" });

            var imageId = Guid.NewGuid();
            var s3Key = $"uploads/{imageId}{ext}";

            await using var stream = file.OpenReadStream();
            var putRequest = new PutObjectRequest
            {
                BucketName = BucketName,
                Key = s3Key,
                InputStream = stream,
                ContentType = file.ContentType
            };
            await minioClient.PutObjectAsync(putRequest, cancellationToken);

            // Save tracking state to Postgres and publish via outbox in a single transaction
            var job = new ImageJob { Id = imageId, Status = "Processing", OriginalS3Key = s3Key };
            dbContext.Images.Add(job);

            // Publish the lightweight queue command (stored in outbox, sent after SaveChangesAsync)
            await publishEndpoint.Publish(new ResizeImageCommand(imageId, s3Key, Width: 800, Height: 600), cancellationToken);
            await dbContext.SaveChangesAsync(cancellationToken);

            return Results.Accepted($"/api/images/status/{imageId}", new { Id = imageId, Status = "Processing" });
        })
        .DisableAntiforgery();

        // 2. ENDPOINT: Client Polling for MinIO Pre-signed Download Links
        app.MapGet("/api/images/status/{id:guid}", async (Guid id, AppDbContext dbContext, IAmazonS3 minioClient) =>
        {
            var job = await dbContext.Images.FindAsync(new object[] { id }, CancellationToken.None);
            if (job == null) return Results.NotFound();

            if (job.Status == "Completed" && !string.IsNullOrEmpty(job.ResizedS3Key))
            {
                // Generates a direct temporary download URL from your MinIO server
                var downloadUrl = minioClient.GetPreSignedURL(new GetPreSignedUrlRequest
                {
                    BucketName = BucketName,
                    Key = job.ResizedS3Key,
                    Expires = DateTime.UtcNow.AddMinutes(30)
                });

                return Results.Ok(new { Id = job.Id, Status = job.Status, DownloadUrl = downloadUrl });
            }

            return Results.Ok(new { Id = job.Id, Status = job.Status });
        });
    }
}