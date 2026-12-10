using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FishyFlip;
using FishyFlip.Lexicon.App.Bsky.Actor;
using FishyFlip.Lexicon.App.Bsky.Graph;
using FishyFlip.Models;
using Microsoft.Extensions.DependencyInjection;
using UniSky.Services;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace UniSky.Controls.Moderation;

/// <summary>
/// Lists the accounts you've blocked or muted, each with a button to undo it.
/// </summary>
internal static class AccountListDialog
{
    public static Task ShowBlockedAsync(XamlRoot xamlRoot = null)
        => ShowAsync(blocked: true, xamlRoot);

    public static Task ShowMutedAsync(XamlRoot xamlRoot = null)
        => ShowAsync(blocked: false, xamlRoot);

    private static async Task ShowAsync(bool blocked, XamlRoot xamlRoot)
    {
        var protocol = ServiceContainer.Scoped.GetRequiredService<IProtocolService>().Protocol;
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

        var content = new StackPanel { MinWidth = 280 };
        content.Children.Add(new TextBlock
        {
            Text = blocked
                ? "Blocked accounts can't reply in your threads, mention you, or otherwise interact with you."
                : "Muted accounts have their posts removed from your feeds and notifications. Mutes are private.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.Resources["SystemControlForegroundBaseMediumBrush"],
            Margin = new Thickness(0, 0, 0, 8)
        });
        content.Children.Add(list);
        content.Children.Add(progress);
        content.Children.Add(status);
        content.Children.Add(loadMore);

        var dialog = new ContentDialog
        {
            Title = blocked ? "Blocked accounts" : "Muted accounts",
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

        UIElement CreateRow(ProfileView profile)
        {
            var grid = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var name = string.IsNullOrWhiteSpace(profile.DisplayName) ? profile.Handle?.ToString() : profile.DisplayName;
            var text = new TextBlock
            {
                Text = $"{name}\n@{profile.Handle}",
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            grid.Children.Add(text);

            var undoText = blocked ? "Unblock" : "Unmute";
            var redoText = blocked ? "Block" : "Mute";
            var blockUri = profile.Viewer?.Blocking;
            var active = true;

            var button = new Button
            {
                Content = undoText,
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            Windows.UI.Xaml.Automation.AutomationProperties.SetName(button, $"{undoText} {name}");
            Grid.SetColumn(button, 1);
            grid.Children.Add(button);

            button.Click += async (_, _) =>
            {
                button.IsEnabled = false;
                SetStatus(null, false);
                try
                {
                    if (blocked)
                    {
                        if (active)
                        {
                            if (blockUri?.Rkey is not { } rkey)
                                throw new InvalidOperationException("This block couldn't be found.");
                            _ = (await protocol.DeleteBlockAsync(protocol.Session.Did, rkey)).HandleResult();
                            blockUri = null;
                        }
                        else
                        {
                            blockUri = (await protocol.CreateBlockAsync(profile.Did, DateTime.UtcNow)).HandleResult()?.Uri;
                        }
                    }
                    else if (active)
                    {
                        _ = (await protocol.Graph.UnmuteActorAsync(profile.Did)).HandleResult();
                    }
                    else
                    {
                        _ = (await protocol.Graph.MuteActorAsync(profile.Did)).HandleResult();
                    }

                    active = !active;
                    button.Content = active ? undoText : redoText;
                    Windows.UI.Xaml.Automation.AutomationProperties.SetName(button, $"{button.Content} {name}");
                }
                catch (Exception ex)
                {
                    SetStatus($"Couldn't update {name}: {ex.Message}", true);
                }
                finally
                {
                    button.IsEnabled = true;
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
                IEnumerable<ProfileView> profiles;
                if (blocked)
                {
                    var page = (await protocol.Graph.GetBlocksAsync(50, cursor)).HandleResult();
                    profiles = page?.Blocks;
                    cursor = page?.Cursor;
                }
                else
                {
                    var page = (await protocol.Graph.GetMutesAsync(50, cursor)).HandleResult();
                    profiles = page?.Mutes;
                    cursor = page?.Cursor;
                }

                var items = profiles?.ToList() ?? [];
                foreach (var profile in items)
                {
                    list.Children.Add(CreateRow(profile));
                    shown++;
                }

                hasMore = items.Count > 0 && !string.IsNullOrWhiteSpace(cursor);
                if (shown == 0)
                    SetStatus(blocked ? "You haven't blocked any accounts." : "You haven't muted any accounts.", false);
            }
            catch (Exception ex)
            {
                SetStatus("Couldn't load accounts: " + ex.Message, true);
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
    }
}
