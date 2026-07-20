using System;

namespace MinimalWebApiOutbox.Messages;

public record ResizeImageCommand(Guid ImageId, string S3Key, int Width, int Height);