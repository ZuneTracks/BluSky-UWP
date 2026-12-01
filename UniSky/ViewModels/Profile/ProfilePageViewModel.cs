using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FishyFlip.Lexicon.App.Bsky.Graph;
using FishyFlip.Lexicon.Com.Atproto.Admin;
using UniSky.Controls.Lists;
using UniSky.Controls.Moderation;
using UniSky.Controls.ProfileEditing;
using Windows.ApplicationModel.DataTransfer;
using FishyFlip;
using FishyFlip.Lexicon;
using FishyFlip.Lexicon.App.Bsky.Actor;
using FishyFlip.Models;
using FishyFlip.Tools;
using Humanizer;
using Microsoft.Extensions.DependencyInjection;
using UniSky.Extensions;
using UniSky.Helpers;
using UniSky.Helpers.Interop;
using UniSky.ViewModels.Text;
using UniSky.Services;
using UniSky.Services.Navigation;
using Windows.Foundation.Metadata;
using Windows.Phone;
using Windows.Storage.Streams;
using Windows.UI;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;

namespace UniSky.ViewModels.Profile;

public partial class ProfilePageViewModel : ProfileViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Followers))]
    private int followerCount;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Following))]
    private int followingCount;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Posts))]
    private int postCount;

    [ObservableProperty]
    private ProfileFeedViewModel selectedFeed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Theme))]
    private bool? isLight;
    [ObservableProperty]
    private Color avatarColor;

    [ObservableProperty]
    private IList<FacetInline> bioInlines;

    private static readonly HttpClient linksClient = new HttpClient();

    private string bioSource;
    private Uri website;
    private IReadOnlyList<ProfileLinkViewModel> profileLinks = [];

    public ObservableCollection<ProfileLinkViewModel> Links { get; } = [];

    public bool HasLinks
        => Links.Count > 0;

    public Visibility ShowBio
        => !string.IsNullOrWhiteSpace(Bio) || Links.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    public ElementTheme Theme
        => IsLight.HasValue ? IsLight.Value ? ElementTheme.Dark : ElementTheme.Light : ElementTheme.Default;

    public string Followers
        => FollowerCount.ToMetric(decimals: 2);
    public string Following
        => FollowingCount.ToMetric(decimals: 2);
    public string Posts
        => PostCount.ToMetric(decimals: 2);

    public ObservableCollection<ProfileFeedViewModel> Feeds { get; }

    public ProfilePageViewModel() : this(null, (ATIdentifier)null) { }

    public ProfilePageViewModel(INavigationContext navigation) : this(navigation, (ATIdentifier)null) { }


    public ProfilePageViewModel(INavigationContext navigation, ATIdentifier actor)
        : base(navigation)
    {
        this.id = actor ?? ServiceContainer.Scoped.GetRequiredService<IProtocolService>().Protocol.Session?.Did;

        Feeds = [];
        SelectedFeed = null;
        Task.Run(LoadAsync);
    }

    public ProfilePageViewModel(INavigationContext navigation, ATObject profile)
        : base(navigation, profile)
    {
        var protocol = ServiceContainer.Scoped.GetRequiredService<IProtocolService>();
        if (profile is ProfileViewDetailed detailed)
        {
            Populate(detailed);
        }

        Feeds = [];
        AddFeeds(profile, protocol);

        Task.Run(LoadAsync);
    }

    public async Task RefreshAsync()
    {
        if (IsLoading)
            return;

        Error = null!;
        var feed = SelectedFeed;
        await Task.WhenAll(
            Task.Run(LoadAsync),
            feed?.RefreshAsync() ?? Task.CompletedTask);
    }

    private async Task LoadAsync()
    {
        using var context = this.GetLoadingContext();

        try
        {
            var protocol = ServiceContainer.Scoped.GetRequiredService<IProtocolService>();
            var profile = (await protocol.Protocol.GetProfileAsync(this.id).ConfigureAwait(false))
                .HandleResult();

            syncContext.Post(() =>
            {
                if (Feeds.Count == 0)
                    AddFeeds(profile, protocol);

                Populate(profile);
            });

            if (profile.Did != null)
                _ = LoadLinksAsync(profile.Did);

            await CalculateLightnessAsync(profile)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            this.SetErrored(ex);
        }
    }

    private void AddFeeds(ATObject profile, IProtocolService protocol)
    {
        Feeds.Add(new ProfileFeedViewModel(this, "posts_no_replies", profile, protocol));
        Feeds.Add(new ProfileFeedViewModel(this, "posts_with_replies", profile, protocol));
        Feeds.Add(new ProfileFeedViewModel(this, "posts_with_media", profile, protocol));
        Feeds.Add(new ProfileFeedViewModel(this, "posts_with_video", profile, protocol));

        // Only your own likes are visible to you.
        var did = profile switch
        {
            ProfileViewDetailed detailed => detailed.Did,
            ProfileView view => view.Did,
            ProfileViewBasic basic => basic.Did,
            _ => null
        };
        if (did != null && did.ToString() == protocol.Protocol.Session?.Did?.ToString())
            Feeds.Add(new ProfileFeedViewModel(this, "likes", profile, protocol));

        SelectedFeed = Feeds[0];
    }

    public bool IsNotMe
        => !IsMe;

    public string MuteText
        => IsMuted ? "Unmute account" : "Mute account";

    public string BlockText
        => IsBlocking ? "Unblock account" : "Block account";

    private string ProfileUrl
    {
        get
        {
            var handle = Handle?.TrimStart('@');
            var actor = !string.IsNullOrEmpty(handle) && handle.Contains(".") && !handle.Contains(" ") ? handle : Did?.ToString();
            return "https://bsky.app/profile/" + actor;
        }
    }

    [RelayCommand]
    private void CopyLink()
    {
        var url = ProfileUrl;
        var package = new DataPackage();
        package.SetWebLink(new Uri(url));
        package.SetText(url);
        Clipboard.SetContent(package);
    }

    [RelayCommand]
    private void Share()
    {
        var manager = DataTransferManager.GetForCurrentView();
        void OnDataRequested(DataTransferManager sender, DataRequestedEventArgs args)
        {
            manager.DataRequested -= OnDataRequested;
            args.Request.Data.Properties.Title = Name ?? Handle;
            args.Request.Data.SetWebLink(new Uri(ProfileUrl));
            args.Request.Data.SetText(ProfileUrl);
        }

        manager.DataRequested += OnDataRequested;
        DataTransferManager.ShowShareUI();
    }

    [RelayCommand]
    private void SearchPosts()
    {
        var handle = Handle?.TrimStart('@');
        var actor = !string.IsNullOrEmpty(handle) && handle.Contains(".") && !handle.Contains(" ") ? handle : Did?.ToString();
        Navigate(new NavigationRequest(NavigationRoute.Search("from:" + actor)));
    }

    [RelayCommand]
    private async Task ToggleMuteAsync()
    {
        if (Did is not ATDid did || IsMe)
            return;

        var mute = !IsMuted;
        try
        {
            var protocol = ServiceContainer.Scoped.GetRequiredService<IProtocolService>().Protocol;
            if (mute)
                _ = (await protocol.Graph.MuteActorAsync(did)).HandleResult();
            else
                _ = (await protocol.Graph.UnmuteActorAsync(did)).HandleResult();

            IsMuted = mute;
        }
        catch (Exception ex)
        {
            await ListDialogs.ShowErrorAsync(mute ? "Couldn't mute account" : "Couldn't unmute account", ex);
        }
    }

    [RelayCommand]
    private async Task ToggleBlockAsync()
    {
        if (Did is not ATDid did || IsMe)
            return;

        var block = !IsBlocking;
        if (block && !await ListDialogs.ConfirmAsync("Block account?",
            "Blocked accounts can't reply in your threads, mention you, or interact with you. You won't see their content.",
            "Block"))
            return;

        try
        {
            var protocol = ServiceContainer.Scoped.GetRequiredService<IProtocolService>().Protocol;
            if (block)
            {
                blockUri = (await protocol.CreateBlockAsync(did, DateTime.UtcNow)).HandleResult()?.Uri;
            }
            else
            {
                if (blockUri == null)
                    return;

                _ = (await protocol.DeleteBlockAsync(protocol.Session.Did, blockUri.Rkey)).HandleResult();
                blockUri = null;
            }

            IsBlocking = block;
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            await ListDialogs.ShowErrorAsync(block ? "Couldn't block account" : "Couldn't unblock account", ex);
        }
    }

    [RelayCommand]
    private async Task ReportAsync()
    {
        if (Did is not ATDid did || IsMe)
            return;

        var report = await ReportPostDialog.ShowAsync("account");
        if (report == null)
            return;

        try
        {
            var protocol = ServiceContainer.Scoped.GetRequiredService<IProtocolService>().Protocol;
            _ = (await protocol.Moderation.CreateReportAsync(report.ReasonType, new RepoRef(did), report.Details))
                .HandleResult();

            await ReportPostDialog.ShowSubmittedAsync();
        }
        catch (Exception ex)
        {
            await ListDialogs.ShowErrorAsync("Couldn't send report", ex);
        }
    }

    [RelayCommand]
    private async Task EditProfileAsync()
    {
        if (!IsMe)
            return;

        if (await EditProfileDialog.ShowAsync())
            await RefreshAsync();
    }

    private void Populate(ProfileViewDetailed profile)
    {
        base.Populate(profile);

        this.FollowerCount = (int)profile.FollowersCount;
        this.FollowingCount = (int)profile.FollowsCount;
        this.PostCount = (int)profile.PostsCount;
        this.website = ParseWebsite(profile.Website);
        UpdateLinks();
    }

    private void UpdateLinks()
    {
        var links = profileLinks.ToList();
        if (website != null && !links.Any(l => l.Url == website))
            links.Insert(0, new ProfileLinkViewModel(null, website, null));

        Links.Clear();
        foreach (var link in links)
            Links.Add(link);

        OnPropertyChanged(nameof(HasLinks));
        OnPropertyChanged(nameof(ShowBio));
    }

    // FishyFlip 4.3 doesn't know about profile links (app.bsky.actor.link), so read them from the raw profile view.
    private async Task LoadLinksAsync(ATDid did)
    {
        try
        {
            var url = "https://public.api.bsky.app/xrpc/app.bsky.actor.getProfile?actor=" + Uri.EscapeDataString(did.ToString());
            using var response = await linksClient.GetAsync(url).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return;

            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
            if (!document.RootElement.TryGetProperty("links", out var items) || items.ValueKind != JsonValueKind.Array)
                return;

            var links = new List<ProfileLinkViewModel>();
            foreach (var item in items.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    continue;

                var link = ParseWebsite(GetString(item, "url"));
                if (link == null)
                    continue;

                links.Add(new ProfileLinkViewModel(GetString(item, "title"), link, GetString(item, "icon")));
            }

            syncContext.Post(() =>
            {
                profileLinks = links;
                UpdateLinks();
            });
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    private static string GetString(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static Uri ParseWebsite(string website)
    {
        if (string.IsNullOrWhiteSpace(website))
            return null;

        website = website.Trim();
        if (!website.Contains("://"))
            website = "https://" + website;

        return Uri.TryCreate(website, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) ? uri : null;
    }

    // Profile bios carry no facets, so links, hashtags and mentions are detected here like bsky.app does.
    private void UpdateBioInlines()
    {
        var bio = Bio ?? "";
        if (bio == bioSource)
            return;

        bioSource = bio;
        BioInlines = new RichTextViewModel(bio, FacetHelpers.Parse(bio, (ProfileViewDetailed[])null)).Facets;

        var handles = FacetHelpers.HandlesForMentions(bio);
        if (handles.Length > 0)
            _ = ResolveBioMentionsAsync(bio, handles);
    }

    private async Task ResolveBioMentionsAsync(string bio, ATHandle[] handles)
    {
        try
        {
            var protocol = ServiceContainer.Scoped.GetRequiredService<IProtocolService>();
            var profiles = (await protocol.Protocol.Actor.GetProfilesAsync([.. handles.Take(25).Cast<ATIdentifier>()])
                .ConfigureAwait(false))
                .HandleResult();

            var inlines = new RichTextViewModel(bio, FacetHelpers.Parse(bio, [.. profiles.Profiles])).Facets;
            syncContext.Post(() =>
            {
                if (bioSource == bio)
                    BioInlines = inlines;
            });
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    protected override void OnLoadingChanged(bool value)
    {
        if (!ApiInformation.IsApiContractPresent(typeof(PhoneContract).FullName, 1))
            return;

        this.syncContext.Post(() =>
        {
            var statusBar = StatusBar.GetForCurrentView();
            _ = statusBar.ShowAsync();

            statusBar.ProgressIndicator.ProgressValue = null;

            if (value)
            {
                _ = statusBar.ProgressIndicator.ShowAsync();
            }
            else
            {
                _ = statusBar.ProgressIndicator.HideAsync();
            }
        });
    }

    internal void Select(ProfileFeedViewModel profileFeedViewModel)
    {
        SelectedFeed = profileFeedViewModel;
    }

    private async Task CalculateLightnessAsync(ProfileViewDetailed profile)
    {
        var lightness = 0.0f;
        if (string.IsNullOrWhiteSpace(profile.Banner))
            return;

        var randomAccessStreamRef = RandomAccessStreamReference.CreateFromUri(new Uri(urlService.ProcessCdnUrl(profile.Banner)));
        using var randomAccessStream = await randomAccessStreamRef.OpenReadAsync()
            .AsTask()
            .ConfigureAwait(false);

        lightness = await BitmapInterop.GetImageAverageBrightnessAsync(randomAccessStream)
            .ConfigureAwait(false);

        IsLight = lightness < 0.55f;
        Debug.WriteLine(lightness);

        syncContext.Post(() =>
        {
            var safeAreaService = ServiceContainer.Scoped.GetRequiredService<ISafeAreaService>();
            if (IsLight == true)
            {
                safeAreaService.SetTitlebarTheme(ElementTheme.Dark);
            }
            else
            {
                safeAreaService.SetTitlebarTheme(ElementTheme.Light);
            }
        });
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);

        if (e.PropertyName == nameof(IsMe))
            OnPropertyChanged(nameof(IsNotMe));
        else if (e.PropertyName == nameof(IsMuted))
            OnPropertyChanged(nameof(MuteText));
        else if (e.PropertyName == nameof(IsBlocking))
            OnPropertyChanged(nameof(BlockText));

        if (e.PropertyName == nameof(Bio))
        {
            this.OnPropertyChanged(nameof(ShowBio));
            UpdateBioInlines();
        }
    }
}
