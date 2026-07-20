using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using Amazon.S3;
using Amazon.S3.Model;
using System.Net;

namespace MinimalWebApiOutbox.Handlers;

public class GlobalExceptionHandler(ILogger<GlobalExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext, 
        Exception exception, 
        CancellationToken cancellationToken)
    {
        logger.LogError(exception, "Infrastructure error intercepted: {Message}", exception.Message);

        var problemDetails = new ProblemDetails
        {
            Status = StatusCodes.Status500InternalServerError,
            Title = "An unexpected error occurred",
            Detail = "Internal infrastructure failure."
        };

        // Adjust response codes cleanly depending on what broke
        if (exception is OperationCanceledException)
        {
            // Client disconnected — not a server error
            httpContext.Response.StatusCode = 499; // Client Closed Request
            return true;
        }
        
        if (exception is AmazonS3Exception || exception is HttpRequestException)
        {
            problemDetails.Status = StatusCodes.Status503ServiceUnavailable;
            problemDetails.Title = "Storage Cluster Offline";
            problemDetails.Detail = "The application could not establish a connection to MinIO storage.";
        }
        else if (exception is PostgresException)
        {
            problemDetails.Status = StatusCodes.Status503ServiceUnavailable;
            problemDetails.Title = "Database Failure";
            problemDetails.Detail = "Unable to write or read state from the PostgreSQL database instance.";
        }

        httpContext.Response.StatusCode = problemDetails.Status.Value;
        await httpContext.Response.WriteAsJsonAsync(problemDetails, cancellationToken);

        return true; // Mark as handled so ASP.NET Core sends the structured JSON response
    }
}
