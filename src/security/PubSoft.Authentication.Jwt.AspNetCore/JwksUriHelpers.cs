namespace PubSoft.Authentication.Jwt.AspNetCore;

internal static class JwksUriHelpers
{
    public static Uri Normalize(string uri)
    {
        var parsed = new Uri(uri, UriKind.Absolute);
        if (parsed.AbsolutePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            return parsed;

        var builder = new UriBuilder(parsed)
        {
            Path = parsed.AbsolutePath.TrimEnd('/') + "/.well-known/jwks.json"
        };
        return builder.Uri;
    }

    public static string Redact(string uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed))
            return "<invalid-jwks-uri>";
        var builder = new UriBuilder(parsed)
        {
            UserName = "",
            Password = "",
            Query = "",
            Fragment = ""
        };
        return builder.Uri.AbsoluteUri;
    }
}
