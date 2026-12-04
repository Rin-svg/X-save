namespace HyperFetch.Core;

public static class BrowserHandoffUri
{
    private const int MaximumHandoffLength = 8192;
    private const int MaximumTargetUrlLength = 4096;

    public static bool TryParse(string? value, out string targetUrl)
    {
        targetUrl = string.Empty;
        if (string.IsNullOrWhiteSpace(value) ||
            value.Length > MaximumHandoffLength ||
            !Uri.TryCreate(value, UriKind.Absolute, out var handoff) ||
            !handoff.Scheme.Equals("xsave", StringComparison.OrdinalIgnoreCase) ||
            !handoff.Host.Equals("download", StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrEmpty(handoff.UserInfo) ||
            handoff.Port != -1 ||
            handoff.AbsolutePath != "/" ||
            !string.IsNullOrEmpty(handoff.Fragment))
        {
            return false;
        }

        string? decodedUrl = null;
        foreach (var parameter in handoff.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = parameter.IndexOf('=');
            if (separator <= 0 ||
                !TryDecode(parameter[..separator], out var key) ||
                !key.Equals("url", StringComparison.OrdinalIgnoreCase) ||
                decodedUrl is not null ||
                !TryDecode(parameter[(separator + 1)..], out decodedUrl))
            {
                return false;
            }
        }

        if (decodedUrl is null ||
            decodedUrl.Length > MaximumTargetUrlLength ||
            !Uri.TryCreate(decodedUrl, UriKind.Absolute, out var target) ||
            (target.Scheme != Uri.UriSchemeHttp && target.Scheme != Uri.UriSchemeHttps) ||
            !string.IsNullOrEmpty(target.UserInfo))
        {
            return false;
        }

        targetUrl = target.AbsoluteUri;
        return true;
    }

    private static bool TryDecode(string value, out string decoded)
    {
        try
        {
            decoded = Uri.UnescapeDataString(value.Replace('+', ' '));
            return true;
        }
        catch (UriFormatException)
        {
            decoded = string.Empty;
            return false;
        }
    }
}
