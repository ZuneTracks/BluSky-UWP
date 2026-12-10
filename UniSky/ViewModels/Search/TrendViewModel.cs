using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FishyFlip;
using FishyFlip.Lexicon.App.Bsky.Unspecced;
using FishyFlip.Tools;
using Humanizer;
using UniSky.Navigation;
using UniSky.Services.Navigation;

namespace UniSky.ViewModels.Search;

/// <summary>
/// A trending topic, shown on the search page before you search for anything.
/// </summary>
public class TrendViewModel
{
    public TrendViewModel(int rank, string displayName, string topic, string link, string details)
    {
        Rank = rank.ToString();
        DisplayName = string.IsNullOrWhiteSpace(displayName) ? topic : displayName;
        Topic = topic;
        Link = link;
        Details = details;
    }

    public string Rank { get; }
    public string DisplayName { get; }
    public string Topic { get; }
    public string Link { get; }
    public string Details { get; }
    public bool HasDetails => !string.IsNullOrWhiteSpace(Details);

    /// <summary>
    /// Opens the topic's own feed or page if it has one, otherwise returns the query to search for.
    /// </summary>
    internal NavigationRequest GetRequest()
    {
        if (string.IsNullOrWhiteSpace(Link))
            return null;

        var url = Link.StartsWith("/", StringComparison.Ordinal) ? "https://bsky.app" + Link : Link;
        return NavigationRoute.TryParse(url, out var route) ? new NavigationRequest(route) : null;
    }

    internal static async Task<IReadOnlyList<TrendViewModel>> FetchAsync(ATProtocol protocol, int limit = 10)
    {
        try
        {
            var trends = (await protocol.Unspecced.GetTrendsAsync(limit).ConfigureAwait(false)).HandleResult()?.Trends;
            if (trends is { Count: > 0 })
            {
                return trends.Select((t, i) => new TrendViewModel(i + 1, t.DisplayName, t.Topic, t.Link, Describe(t)))
                    .ToList();
            }
        }
        catch
        {
            // Older servers don't have getTrends, so fall back to the topics list.
        }

        var topics = (await protocol.Unspecced.GetTrendingTopicsAsync(protocol.Session?.Did, limit).ConfigureAwait(false))
            .HandleResult()?.Topics;
        return topics?.Select((t, i) => new TrendViewModel(i + 1, t.DisplayName, t.Topic, t.Link, t.Description))
            .ToList() ?? [];
    }

    private static string Describe(TrendView trend)
    {
        var parts = new List<string>();
        if (trend.PostCount is > 0)
            parts.Add(trend.PostCount == 1 ? "1 post" : $"{((double)trend.PostCount).ToMetric(decimals: 1)} posts");

        if (string.Equals(trend.Status, "hot", StringComparison.OrdinalIgnoreCase))
            parts.Add("Hot");

        if (trend.StartedAt is DateTime started)
            parts.Add("started " + started.Humanize());

        return string.Join(" · ", parts);
    }
}
