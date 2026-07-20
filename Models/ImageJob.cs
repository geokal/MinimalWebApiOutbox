using System;

namespace MinimalWebApiOutbox.Models;

public class ImageJob
{
    public Guid Id { get; set; }
    public string Status { get; set; } = "Pending";
    public string OriginalS3Key { get; set; } = string.Empty;
    public string ResizedS3Key { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
}