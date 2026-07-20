using System;

namespace MinimalWebApiOutbox.Messages;

public record ImageResizeFailed(Guid ImageId, string S3Key, string Reason);