using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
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

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WebsiteText))]
    [NotifyPropertyChangedFor(nameof(HasWebsite))]
    [NotifyPropertyChangedFor(nameof(ShowBio))]
    private Uri website;

    private string bioSource;

    public bool HasWebsite
        => Website != null;

    // Matches bsky.app: the host without "www." plus any path.
    public string WebsiteText
    {
        get
        {
            if (Website == null)
                return "";

            var host = Website.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? Website.Host.Substring(4) : Website.Host;
            var path = Website.AbsolutePath == "/" ? "" : Website.AbsolutePath;
            return host + path;
        }
    }

    public Visibility ShowBio
        => !string.IsNullOrWhiteSpace(Bio) || Website != null ? Visibility.Visible : Visibility.Collapsed;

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

        Feeds =
        [
            new ProfileFeedViewModel(this, "posts_no_replies", profile, protocol),
            new ProfileFeedViewModel(this, "posts_with_replies", profile, protocol),
            new ProfileFeedViewModel(this, "posts_with_media", profile, protocol)
        ];

        SelectedFeed = Feeds[0];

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
                {
                    Feeds.Add(new ProfileFeedViewModel(this, "posts_no_replies", profile, protocol));
                    Feeds.Add(new ProfileFeedViewModel(this, "posts_with_replies", profile, protocol));
                    Feeds.Add(new ProfileFeedViewModel(this, "posts_with_media", profile, protocol));

                    SelectedFeed = Feeds[0];
                }

                Populate(profile);
            });

            await CalculateLightnessAsync(profile)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            this.SetErrored(ex);
        }
    }

    private void Populate(ProfileViewDetailed profile)
    {
        base.Populate(profile);

        this.FollowerCount = (int)profile.FollowersCount;
        this.FollowingCount = (int)profile.FollowsCount;
        this.PostCount = (int)profile.PostsCount;
        this.Website = ParseWebsite(profile.Website);
    }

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

        if (e.PropertyName == nameof(Bio))
        {
            this.OnPropertyChanged(nameof(ShowBio));
            UpdateBioInlines();
        }
    }
}
