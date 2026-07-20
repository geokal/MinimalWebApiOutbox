using System;

namespace MinimalWebApiOutbox.Models.Dtos;

/// <summary>Response returned when an image upload is accepted for processing.</summary>
public class ImageUploadResponse
{
    /// <summary>Unique identifier for the image job.</summary>
    public Guid Id { get; init; }

    /// <summary>Current processing status (e.g., "Processing").</summary>
    public string Status { get; init; } = string.Empty;
}

/// <summary>Response returned when polling for image job status.</summary>
public class ImageStatusResponse
{
    /// <summary>Unique identifier for the image job.</summary>
    public Guid Id { get; init; }

    /// <summary>Current processing status: "Pending", "Processing", "Completed", "Failed".</summary>
    public string Status { get; init; } = string.Empty;

    /// <summary>Pre-signed download URL, only present when status is "Completed".</summary>
    public string? DownloadUrl { get; init; }

    /// <summary>Timestamp when the job was created.</summary>
    public DateTime CreatedAt { get; init; }

    /// <summary>Timestamp when the job was last updated.</summary>
    public DateTime? UpdatedAt { get; init; }
}

/// <summary>Error response returned for bad requests.</summary>
public class ErrorResponse
{
    /// <summary>Human-readable error message.</summary>
    public string Error { get; init; } = string.Empty;
}
