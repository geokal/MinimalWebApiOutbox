using Amazon.S3;
using Amazon.S3.Model;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using MinimalWebApiOutbox.Data;
using MinimalWebApiOutbox.Messages;
using SkiaSharp;

namespace MinimalWebApiOutbox.Consumers;

public class ResizeImageConsumer(
    IAmazonS3 s3Client, 
    AppDbContext dbContext, 
    ILogger<ResizeImageConsumer> logger) : IConsumer<ResizeImageCommand>
{
    private const string BucketName = "my-image-bucket";

    public async Task Consume(ConsumeContext<ResizeImageCommand> context)
    {
        var command = context.Message;
        var outputKey = $"resized/{command.ImageId}.jpg";

        try
        {
            // 1. Download original from S3
            var getRequest = new GetObjectRequest { BucketName = BucketName, Key = command.S3Key };
            using var getResponse = await s3Client.GetObjectAsync(getRequest);
            
            using var memoryStream = new MemoryStream();
            await getResponse.ResponseStream.CopyToAsync(memoryStream);
            memoryStream.Position = 0;

            // 2. Heavy CPU Image Manipulation with SkiaSharp
            using var originalBitmap = SKBitmap.Decode(memoryStream);
            using var resizedBitmap = originalBitmap.Resize(
                new SKSizeI(command.Width, command.Height), 
                new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            
            using var image = SKImage.FromBitmap(resizedBitmap);
            using var data = image.Encode(SKEncodedImageFormat.Jpeg, 85);
            using var outputStream = new MemoryStream();
            data.SaveTo(outputStream);
            outputStream.Position = 0;

            // 3. Upload resized version back to S3
            var putRequest = new PutObjectRequest
            {
                BucketName = BucketName,
                Key = outputKey,
                InputStream = outputStream,
                ContentType = "image/jpeg"
            };
            await s3Client.PutObjectAsync(putRequest);

            // 4. Update job status in Postgres database
            var job = await dbContext.Images.FindAsync(command.ImageId);
            if (job != null)
            {
                job.ResizedS3Key = outputKey;
                job.Status = "Completed";
                await dbContext.SaveChangesAsync();
            }

            logger.LogInformation("Successfully completed resizing for image: {ImageId}", command.ImageId);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to resize image: {ImageId}", command.ImageId);

            // Update job status to Failed
            try
            {
                var job = await dbContext.Images.FindAsync(command.ImageId);
                if (job != null)
                {
                    job.Status = "Failed";
                    await dbContext.SaveChangesAsync();
                }
            }
            catch (Exception dbEx)
            {
                logger.LogError(dbEx, "Failed to update job status to Failed for: {ImageId}", command.ImageId);
            }

            // Publish failure event for downstream visibility
            await context.Publish(new ImageResizeFailed(command.ImageId, command.S3Key, ex.Message));
            throw;
        }
    }
}