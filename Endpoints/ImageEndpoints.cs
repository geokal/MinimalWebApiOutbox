using Amazon.S3;
using Amazon.S3.Model;
using MassTransit;
using Microsoft.AspNetCore.Mvc;
using MinimalWebApiOutbox.Data;
using MinimalWebApiOutbox.Messages;
using MinimalWebApiOutbox.Models;
using MinimalWebApiOutbox.Models.Dtos;

namespace MinimalWebApiOutbox.Endpoints;

public static class ImageEndpoints
{
    public static void MapImageEndpoints(this IEndpointRouteBuilder app)
    {
        // Define constants
        const string bucketName = "my-image-bucket";
        const long maxFileSize = 10 * 1024 * 1024; // 10 MB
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
                    return Results.BadRequest(new ErrorResponse { Error = "No file provided." });

                if (file.Length > maxFileSize)
                    return Results.BadRequest(new ErrorResponse { Error = $"File exceeds maximum size of {maxFileSize / 1024 / 1024} MB." });

                var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
                if (!allowedExtensions.Contains(ext))
                    return Results.BadRequest(new ErrorResponse { Error = $"File type '{ext}' is not allowed. Allowed: {string.Join(", ", allowedExtensions)}" });

                var imageId = Guid.NewGuid();
                var s3Key = $"uploads/{imageId}{ext}";

                // Read file into memory to validate magic bytes before uploading
                await using var memoryStream = new MemoryStream();
                await file.CopyToAsync(memoryStream, cancellationToken);
                memoryStream.Position = 0;

                if (!HasValidMagicBytes(memoryStream, ext))
                    return Results.BadRequest(new ErrorResponse { Error = $"File content does not match expected format for '{ext}' files." });

                memoryStream.Position = 0;
                var putRequest = new PutObjectRequest
                {
                    BucketName = bucketName,
                    Key = s3Key,
                    InputStream = memoryStream,
                    ContentType = file.ContentType
                };
                await minioClient.PutObjectAsync(putRequest, cancellationToken);

                try
                {
                    // Save tracking state to Postgres and publish via outbox in a single transaction
                    var job = new ImageJob { Id = imageId, Status = "Processing", OriginalS3Key = s3Key };
                    dbContext.Images.Add(job);

                    // Publish the lightweight queue command (stored in outbox, sent after SaveChangesAsync)
                    await publishEndpoint.Publish(new ResizeImageCommand(imageId, s3Key, Width: 800, Height: 600), cancellationToken);
                    await dbContext.SaveChangesAsync(cancellationToken);
                }
                catch
                {
                    // If DB/publish fails, remove the orphaned S3 object to avoid wasted storage
                    await minioClient.DeleteObjectAsync(bucketName, s3Key, cancellationToken);
                    throw;
                }

                return Results.Accepted($"/api/images/status/{imageId}", new ImageUploadResponse { Id = imageId, Status = "Processing" });
            })
            .DisableAntiforgery()
            .RequireRateLimiting("upload");

        // 2. ENDPOINT: Client Polling for MinIO Pre-signed Download Links
        app.MapGet("/api/images/status/{id:guid}", async (Guid id, AppDbContext dbContext, IAmazonS3 minioClient, IConfiguration config) =>
            {
                var job = await dbContext.Images.FindAsync(new object[] { id }, CancellationToken.None);
                if (job == null) return Results.NotFound();

                if (job.Status == "Completed" && !string.IsNullOrEmpty(job.ResizedS3Key))
                {
                    var expiryMinutes = config.GetValue<int>("Minio:PreSignedUrlExpiryMinutes", 30);
                    // Generates a direct temporary download URL from your MinIO server
                    var downloadUrl = minioClient.GetPreSignedURL(new GetPreSignedUrlRequest
                    {
                        BucketName = bucketName,
                        Key = job.ResizedS3Key,
                        Expires = DateTime.UtcNow.AddMinutes(expiryMinutes)
                    });

                    return Results.Ok(new ImageStatusResponse { Id = job.Id, Status = job.Status, DownloadUrl = downloadUrl, CreatedAt = job.CreatedAt, UpdatedAt = job.UpdatedAt });
                }

                return Results.Ok(new ImageStatusResponse { Id = job.Id, Status = job.Status, CreatedAt = job.CreatedAt, UpdatedAt = job.UpdatedAt });
            })
            .RequireRateLimiting("status");
    }

    private static bool HasValidMagicBytes(Stream stream, string extension)
    {
        var header = new byte[12];
        if (stream.Read(header, 0, header.Length) < header.Length)
            return false;

        return extension switch
        {
            ".jpg" or ".jpeg" => header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF,
            ".png" => header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47,
            ".webp" => header[0] == 0x52 && header[1] == 0x49 && header[2] == 0x46 && header[3] == 0x46
                       && header[8] == 0x57 && header[9] == 0x45 && header[10] == 0x42 && header[11] == 0x50,
            _ => true // unknown extension, assume valid
        };
    }
}