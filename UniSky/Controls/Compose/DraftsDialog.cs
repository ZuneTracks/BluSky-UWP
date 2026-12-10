using System;
using System.Linq;
using System.Threading.Tasks;
using FishyFlip;
using FishyFlip.Lexicon.App.Bsky.Draft;
using FishyFlip.Tools;
using Humanizer;
using Microsoft.Extensions.DependencyInjection;
using UniSky.Services;
using UniSky.ViewModels.Compose;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace UniSky.Controls.Compose;

/// <summary>
/// Lists your saved drafts. Returns the one you pick, or <see langword="null"/>.
/// </summary>
internal static class DraftsDialog
{
    public static async Task<DraftView> ShowAsync(XamlRoot xamlRoot = null)
    {
        var protocol = ServiceContainer.Scoped.GetRequiredService<IProtocolService>().Protocol;
        DraftView result = null;
        string cursor = null;
        var hasMore = true;
        var shown = 0;

        var list = new StackPanel();
        var progress = new TextBlock
        {
            Text = "Loading…",
            Margin = new Thickness(0, 8, 0, 8)
        };

        var status = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0),
            Visibility = Visibility.Collapsed
        };

        var loadMore = new Button
        {
            Content = "Load more",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(0, 8, 0, 0),
            Visibility = Visibility.Collapsed
        };

        var content = new StackPanel();
        // Dialogs don't shrink to fit small windows on their own, which pushes the delete buttons off screen.
        var windowWidth = xamlRoot?.Size.Width ?? Window.Current?.Bounds.Width ?? 0;
        if (windowWidth > 0)
            content.MaxWidth = Math.Max(200, windowWidth - 80);
        content.Children.Add(list);
        content.Children.Add(progress);
        content.Children.Add(status);
        content.Children.Add(loadMore);

        var dialog = new ContentDialog
        {
            Title = "Drafts",
            Content = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            SecondaryButtonText = "Close"
        };

        void SetStatus(string text, bool error)
        {
            status.Text = text ?? string.Empty;
            status.Foreground = (Brush)Application.Current.Resources[error
                ? "SystemControlErrorTextForegroundBrush"
                : "SystemControlForegroundBaseMediumBrush"];
            status.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        }

        UIElement CreateRow(DraftView view)
        {
            var post = view.Draft?.Posts?.FirstOrDefault();
            var text = post?.Text?.Trim();
            if (string.IsNullOrEmpty(text))
                text = "(No text)";

            var extras = (post?.EmbedImages?.Count ?? 0) + (post?.EmbedVideos?.Count ?? 0);
            var details = (view.UpdatedAt ?? view.CreatedAt)?.Humanize() ?? "";
            if (extras > 0)
                details += $" · {extras} attachment{(extras == 1 ? "" : "s")}";
            if (post?.EmbedRecords?.Count > 0)
                details += " · quote";
            if (!string.IsNullOrWhiteSpace(view.Draft?.DeviceName))
                details += $" · {view.Draft.DeviceName}";

            var grid = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var preview = new StackPanel();
            preview.Children.Add(new TextBlock
            {
                Text = text,
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 3,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            preview.Children.Add(new TextBlock
            {
                Text = details.TrimStart(' ', '·'),
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                Foreground = (Brush)Application.Current.Resources["SystemControlForegroundBaseMediumBrush"],
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            var open = new Button
            {
                Content = preview,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Background = new SolidColorBrush(Windows.UI.Colors.Transparent)
            };
            Windows.UI.Xaml.Automation.AutomationProperties.SetName(open, "Open draft: " + text);
            open.Click += (_, _) =>
            {
                result = view;
                dialog.Hide();
            };
            grid.Children.Add(open);

            var delete = new Button
            {
                Content = new FontIcon { Glyph = "\uE74D", FontSize = 16 },
                Margin = new Thickness(4, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Stretch,
                Background = new SolidColorBrush(Windows.UI.Colors.Transparent)
            };
            ToolTipService.SetToolTip(delete, "Delete draft");
            Windows.UI.Xaml.Automation.AutomationProperties.SetName(delete, "Delete draft");
            Grid.SetColumn(delete, 1);
            grid.Children.Add(delete);

            delete.Click += async (_, _) =>
            {
                delete.IsEnabled = open.IsEnabled = false;
                SetStatus(null, false);
                try
                {
                    await ComposeViewModel.DeleteDraftAsync(protocol, view);
                    list.Children.Remove(grid);
                    if (--shown == 0 && !hasMore)
                        SetStatus("You don't have any drafts.", false);
                }
                catch (Exception ex)
                {
                    delete.IsEnabled = open.IsEnabled = true;
                    SetStatus("Couldn't delete the draft: " + ex.Message, true);
                }
            };

            return grid;
        }

        async Task LoadAsync()
        {
            if (!hasMore)
                return;

            loadMore.Visibility = Visibility.Collapsed;
            progress.Visibility = Visibility.Visible;
            SetStatus(null, false);
            try
            {
                var page = (await protocol.GetDraftsAsync(25, cursor)).HandleResult();
                var drafts = page?.Drafts ?? [];
                cursor = page?.Cursor;

                foreach (var draft in drafts)
                {
                    list.Children.Add(CreateRow(draft));
                    shown++;
                }

                hasMore = drafts.Count > 0 && !string.IsNullOrWhiteSpace(cursor);
                if (shown == 0)
                    SetStatus("You don't have any drafts.", false);
            }
            catch (Exception ex)
            {
                SetStatus("Couldn't load drafts: " + ex.Message, true);
            }
            finally
            {
                progress.Visibility = Visibility.Collapsed;
                loadMore.Visibility = hasMore ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        loadMore.Click += async (_, _) => await SafeLoadAsync();

        async Task SafeLoadAsync()
        {
            try
            {
                await LoadAsync();
            }
            catch (Exception ex)
            {
                progress.Visibility = Visibility.Collapsed;
                status.Text = "Something went wrong: " + ex.Message;
                status.Visibility = Visibility.Visible;
            }
        }

        if (xamlRoot != null)
            dialog.XamlRoot = xamlRoot;

        // Start loading straight away rather than waiting for Opened, which doesn't
        // reliably fire for dialogs shown in secondary windows.
        _ = SafeLoadAsync();
        await dialog.ShowAsync();
        return result;
    }
}
