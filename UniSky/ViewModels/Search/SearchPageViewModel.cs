using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using UniSky.Services;
using UniSky.Services.Navigation;

namespace UniSky.ViewModels.Search;

public partial class SearchPageViewModel : ViewModelBase
{
    private readonly IProtocolService protocolService;

    [ObservableProperty]
    private string searchQuery;
    [ObservableProperty]
    private SearchFeedViewModel selectedFeed;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowTrends))]
    private bool hasQuery;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowTrends))]
    private bool hasTrends;

    public ObservableCollection<TrendViewModel> Trends { get; } = [];

    /// <summary>
    /// Trending topics are shown until you search for something.
    /// </summary>
    public bool ShowTrends => HasTrends && !HasQuery;

    public ObservableCollection<SearchFeedViewModel> SearchFeeds { get; }

    public SearchPageViewModel(INavigationContext navigation, IProtocolService protocolService)
        : base(navigation)
    {
        this.protocolService = protocolService;
        this.SearchFeeds = [
            new SearchFeedViewModel(this, "latest", protocolService),
            new SearchFeedViewModel(this, "top", protocolService),
            new SearchFeedViewModel(this, "people", protocolService),
        ];

        SelectedFeed = SearchFeeds[0];
        _ = LoadTrendsAsync();
    }

    private async Task LoadTrendsAsync()
    {
        try
        {
            var trends = await TrendViewModel.FetchAsync(protocolService.Protocol);
            Trends.Clear();
            foreach (var trend in trends)
                Trends.Add(trend);

            HasTrends = Trends.Count > 0;
        }
        catch
        {
            // Trending is optional; search still works without it.
        }
    }

    public void OpenTrend(TrendViewModel trend)
    {
        if (trend == null)
            return;

        if (!Navigate(trend.GetRequest()))
        {
            SearchQuery = trend.DisplayName;
            DoQuery(trend.DisplayName);
        }
    }

    public async Task UpdateSuggestionsAsync()
    {

    }

    public void DoQuery(string queryText)
    {
        HasQuery = !string.IsNullOrWhiteSpace(queryText);
        foreach (var feed in SearchFeeds)
        {
            feed.DoQuery(queryText);
        }
    }

    internal void Select(SearchFeedViewModel searchFeedViewModel)
    {
        SelectedFeed = searchFeedViewModel;
    }
}
