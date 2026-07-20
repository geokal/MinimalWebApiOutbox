using Amazon.S3;
using Amazon.S3.Util;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

public class MinioInitializer(IAmazonS3 minioClient, ILogger<MinioInitializer> logger) : IHostedService
{
    private const string BucketName = "my-image-bucket";

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            logger.LogInformation("Checking if MinIO bucket '{BucketName}' exists...", BucketName);

            // Check if the bucket already exists using the AmazonS3Util
            bool bucketExists = await AmazonS3Util.DoesS3BucketExistV2Async(minioClient, BucketName);

            if (!bucketExists)
            {
                logger.LogWarning("Bucket '{BucketName}' not found. Creating it now...", BucketName);
                
                await minioClient.PutBucketAsync(new Amazon.S3.Model.PutBucketRequest
                {
                    BucketName = BucketName
                }, cancellationToken);

                logger.LogInformation("Successfully created MinIO bucket '{BucketName}'.", BucketName);
            }
            else
            {
                logger.LogInformation("MinIO bucket '{BucketName}' already exists.", BucketName);
            }
        }
        catch (Exception ex)
        {
            logger.LogCritical(ex, "Failed to initialize MinIO bucket configuration.");
            throw; // Fail fast if your storage infrastructure is unreachable
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}