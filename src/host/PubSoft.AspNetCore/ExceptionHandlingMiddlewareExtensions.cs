using PubSoft.AspNetCore;

namespace Microsoft.AspNetCore.Builder;

/// <summary>Registration for the exception-handling middleware.</summary>
public static class ExceptionHandlingMiddlewareExtensions
{
    /// <summary>Adds the exception-handling middleware.</summary>
    public static IApplicationBuilder UsePubSoftExceptionHandling(this IApplicationBuilder app)
        => app.UseMiddleware<ExceptionHandlingMiddleware>();
}
