using Microsoft.Extensions.Logging;

namespace ServerGrid.Blazor;

/// <summary>Turns load failures into text safe to show users. Anything unexpected is logged, never shown.</summary>
internal static class GridErrors
{
    public const string Unexpected = "Something went wrong. Try again, or contact support if it keeps happening.";

    /// <summary>
    /// The message for the user: the exception's own message for problems the user can act on (an invalid filter
    /// value, no access), otherwise <see cref="Unexpected"/>, after logging the exception.
    /// </summary>
    public static string ForUser(Exception error, ILogger logger, string? gridId)
    {
        if (error is GridQueryException or UnauthorizedAccessException) return error.Message;
        logger.LogError(error, "Grid '{GridId}' failed to load.", gridId);
        return Unexpected;
    }
}
