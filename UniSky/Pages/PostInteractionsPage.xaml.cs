using Microsoft.Extensions.DependencyInjection;
using Microsoft.Toolkit.Uwp.UI.Extensions;
using UniSky.Navigation;
using UniSky.Services;
using UniSky.Services.Navigation;
using UniSky.ViewModels.Posts;
using UniSky.ViewModels.Profile;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace UniSky.Pages;

public sealed partial class PostInteractionsPage : Page
{
    public PostInteractionsPageViewModel ViewModel
    {
        get => (PostInteractionsPageViewModel)GetValue(ViewModelProperty);
        set => SetValue(ViewModelProperty, value);
    }

    public static readonly DependencyProperty ViewModelProperty =
        DependencyProperty.Register(nameof(ViewModel), typeof(PostInteractionsPageViewModel), typeof(PostInteractionsPage), new PropertyMetadata(null));

    public PostInteractionsPage()
    {
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        var safeAreaService = ServiceContainer.Scoped.GetRequiredService<ISafeAreaService>();
        safeAreaService.SetTitlebarTheme(ElementTheme.Default);
        safeAreaService.SafeAreaUpdated += OnSafeAreaUpdated;

        if (ViewModel != null || e.Parameter is not NavigationRequest request || !request.Route.TryToAtUri(out var uri))
            return;

        DataContext = ViewModel = ActivatorUtilities.CreateInstance<PostInteractionsPageViewModel>(
            ServiceContainer.Scoped,
            NavigationScopeHost.FindFor(Frame),
            uri,
            request.Route.Kind);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        ServiceContainer.Scoped.GetRequiredService<ISafeAreaService>().SafeAreaUpdated -= OnSafeAreaUpdated;
    }

    private void OnSafeAreaUpdated(object sender, SafeAreaUpdatedEventArgs e)
    {
        var themeService = ServiceContainer.Scoped.GetRequiredService<IThemeService>();
        TitleBarPadding.Height = themeService.GetTheme() == AppTheme.SunValley
            ? new GridLength(0)
            : new GridLength(e.SafeArea.Bounds.Top);
    }

    private void RootList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not ProfileViewModel profile)
            return;

        var container = RootList.ContainerFromItem(e.ClickedItem);
        profile.OpenProfileCommand.Execute(container?.FindDescendantByName("ProfileImage"));
    }
}