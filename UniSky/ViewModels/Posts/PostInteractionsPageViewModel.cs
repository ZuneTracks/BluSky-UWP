using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using FishyFlip;
using FishyFlip.Lexicon.App.Bsky.Actor;
using FishyFlip.Lexicon.App.Bsky.Feed;
using FishyFlip.Models;
using FishyFlip.Tools;
using UniSky.Moderation;
using UniSky.Services;
using UniSky.Services.Navigation;
using UniSky.ViewModels.Profile;

namespace UniSky.ViewModels.Posts;

/// <summary>
/// Who liked, reposted or quoted a post, as tabs like the search page.
/// </summary>
public partial class PostInteractionsPageViewModel : ViewModelBase
{
    [ObservableProperty]
    private PostInteractionsTabViewModel selectedTab;

    public ObservableCollection<PostInteractionsTabViewModel> Tabs { get; }

    public PostInteractionsPageViewModel(INavigationContext navigation,
                                         IProtocolService protocolService,
                                         IModerationService moderationService,
                                         ATUri uri,
                                         string kind)
        : base(navigation)
    {
        Tabs = [
            new PostInteractionsTabViewModel(this, RouteKinds.LikedBy, "Likes", "No likes yet.", uri, protocolService, moderationService),
            new PostInteractionsTabViewModel(this, RouteKinds.RepostedBy, "Reposts", "No reposts yet.", uri, protocolService, moderationService),
            new PostInteractionsTabViewModel(this, RouteKinds.Quotes, "Quotes", "No quotes yet.", uri, protocolService, moderationService),
        ];

        SelectedTab = Tabs.FirstOrDefault(t => t.Kind == kind) ?? Tabs[0];
    }

    partial void OnSelectedTabChanged(PostInteractionsTabViewModel value)
    {
        foreach (var tab in Tabs)
            tab.Selected = tab == value;

        value?.EnsureLoaded();
    }
}

public partial class PostInteractionsTabViewModel : ViewModelBase
{
    private readonly PostInteractionsPageViewModel parent;
    private readonly ATUri uri;
    private readonly IProtocolService protocolService;
    private readonly IModerationService moderationService;

    [ObservableProperty]
    private PagedItemCollection items;
    [ObservableProperty]
    private bool selected;
    [ObservableProperty]
    private bool isEmpty;

    public PostInteractionsTabViewModel(PostInteractionsPageViewModel parent,
                                        string kind,
                                        string name,
                                        string emptyText,
                                        ATUri uri,
                                        IProtocolService protocolService,
                                        IModerationService moderationService)
        : base(parent.Navigation)
    {
        this.parent = parent;
        this.uri = uri;
        this.protocolService = protocolService;
        this.moderationService = moderationService;
        Kind = kind;
        Name = name;
        EmptyText = emptyText;
    }

    public string Kind { get; }
    public string Name { get; }
    public string EmptyText { get; }

    partial void OnSelectedChanged(bool value)
    {
        if (value)
            parent.SelectedTab = this;
    }

    internal void EnsureLoaded()
    {
        if (Items != null)
            return;

        var collection = new PagedItemCollection(this, FetchAsync, Map);
        collection.PageLoaded += (_, _) => IsEmpty = collection.Count == 0 && !collection.HasMoreItems && !IsErrored;
        Items = collection;
    }

    private async System.Threading.Tasks.Task<(System.Collections.Generic.IEnumerable<object>, string)> FetchAsync(string cursor, int limit)
    {
        var protocol = protocolService.Protocol;
        switch (Kind)
        {
            case RouteKinds.LikedBy:
                var likes = (await protocol.Feed.GetLikesAsync(uri, limit: limit, cursor: cursor).ConfigureAwait(false))
                    .HandleResult();
                return (likes.Likes.Select(l => (object)l.Actor), likes.Cursor);
            case RouteKinds.RepostedBy:
                var reposts = (await protocol.Feed.GetRepostedByAsync(uri, limit: limit, cursor: cursor).ConfigureAwait(false))
                    .HandleResult();
                return (reposts.RepostedBy.Cast<object>(), reposts.Cursor);
            default:
                var quotes = (await protocol.Feed.GetQuotesAsync(uri, limit: limit, cursor: cursor).ConfigureAwait(false))
                    .HandleResult();
                return (quotes.Posts.Cast<object>(), quotes.Cursor);
        }
    }

    private object Map(object item)
    {
        var moderator = new Moderator(moderationService.ModerationOptions);
        return item switch
        {
            ProfileView profile when !moderator.ModerateProfile(profile).GetUI(ModerationContext.ProfileList).Filter
                => new ProfileViewModel(Navigation, profile),
            PostView post when !moderator.ModeratePost(post).GetUI(ModerationContext.ContentList).Filter
                => new PostViewModel(Navigation, post),
            _ => null
        };
    }
}
