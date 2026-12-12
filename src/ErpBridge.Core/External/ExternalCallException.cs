using System.Net;
using ErpBridge.Core.Domain;

namespace ErpBridge.Core.External;

public enum ExternalFailureKind { Timeout, ServerError, BadResponse, Rejected, Network }

/// <summary>A failed call to an external system, already classified as worth retrying or not.</summary>
public sealed class ExternalCallException : Exception
{
    public ExternalCallException(ExternalSystem system, ExternalFailureKind kind, string message, int? statusCode = null, Exception? inner = null)
        : base(message, inner)
    {
        System = system;
        Kind = kind;
        StatusCode = statusCode;
    }

    public ExternalSystem System { get; }
    public ExternalFailureKind Kind { get; }
    public int? StatusCode { get; }

    /// <summary>Rejections (4xx other than 408/429) will fail the same way again; everything else may succeed on retry.</summary>
    public bool IsTransient => Kind != ExternalFailureKind.Rejected;

    public static ExternalFailureKind ClassifyStatus(HttpStatusCode status)
    {
        var code = (int)status;
        if (code == 408 || code == 429 || code >= 500) return ExternalFailureKind.ServerError;
        return ExternalFailureKind.Rejected;
    }
}
