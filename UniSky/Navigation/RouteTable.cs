using System;
using System.Collections.Generic;
using UniSky.Pages;
using UniSky.Services.Navigation;

namespace UniSky.Navigation;

internal class RouteTable : IRouteTable
{
    private readonly Dictionary<string, Type> _pages
        = new(StringComparer.Ordinal);

    public RouteTable()
    {
        Map(RouteKinds.Profile, typeof(ProfilePage));
        Map(RouteKinds.Post, typeof(ThreadPage));
        Map(RouteKinds.Feed, typeof(FeedsPage));
        Map(RouteKinds.List, typeof(ListPage));
        // Searches with a query (and hashtags) open a results page in the current tab.
        Map(RouteKinds.LikedBy, typeof(PostInteractionsPage));
        Map(RouteKinds.RepostedBy, typeof(PostInteractionsPage));
        Map(RouteKinds.Quotes, typeof(PostInteractionsPage));
        Map(RouteKinds.Search, typeof(SearchPage));
        Map(RouteKinds.Tag, typeof(SearchPage));
    }

    public void Map(string kind, Type pageType)
    {
        if (string.IsNullOrEmpty(kind))
            throw new ArgumentException("Route kind may not be empty.", nameof(kind));
        if (pageType == null)
            throw new ArgumentNullException(nameof(pageType));

        _pages[kind] = pageType;
    }

    public bool TryResolve(NavigationRoute route, out Type pageType)
    {
        if (route != null)
            return _pages.TryGetValue(route.Kind, out pageType);

        pageType = null;
        return false;
    }

    public bool TryCreateRoute(object payload, out NavigationRoute route)
        => RouteFactory.TryCreateRoute(payload, out route);
}
