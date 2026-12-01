using System;

namespace UniSky.ViewModels.Profile;

public class ProfileLinkViewModel
{
    public ProfileLinkViewModel(string title, Uri url, string icon)
    {
        Url = url;
        Icon = string.IsNullOrWhiteSpace(icon) ? null : icon;
        Title = string.IsNullOrWhiteSpace(title) ? ShortUrl(url) : title.Trim();
    }

    public string Title { get; }
    public Uri Url { get; }
    public string Icon { get; }

    public bool HasIcon
        => Icon != null;

    // Matches bsky.app: the host without "www." plus any path.
    private static string ShortUrl(Uri url)
    {
        var host = url.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? url.Host.Substring(4) : url.Host;
        var path = url.AbsolutePath == "/" ? "" : url.AbsolutePath;
        return host + path;
    }
}
