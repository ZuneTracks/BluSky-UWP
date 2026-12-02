using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using UniSky.Services;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace UniSky.Controls.Chats;

/// <summary>
/// Like bsky.app's new chat dialog: lists your followers, searches people as you type, and
/// returns whoever you pick.
/// </summary>
internal static class NewChatDialog
{
    public static async Task<ChatRecipient> ShowAsync()
    {
        var chatService = ServiceContainer.Scoped.GetRequiredService<IChatService>();
        var shown = new List<ChatRecipient>();
        IReadOnlyList<ChatRecipient> followers = null;
        CancellationTokenSource searchCts = null;
        ChatRecipient result = null;

        var search = new TextBox
        {
            PlaceholderText = "Search for a name or handle",
            IsSpellCheckEnabled = false,
            InputScope = new Windows.UI.Xaml.Input.InputScope
            {
                Names = { new Windows.UI.Xaml.Input.InputScopeName(Windows.UI.Xaml.Input.InputScopeNameValue.EmailNameOrAddress) }
            }
        };
        Windows.UI.Xaml.Automation.AutomationProperties.SetName(search, "Search people");

        var heading = new TextBlock
        {
            Text = "Your followers",
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Margin = new Thickness(0, 12, 0, 4)
        };

        var list = new ListView
        {
            SelectionMode = ListViewSelectionMode.None,
            IsItemClickEnabled = true,
            MaxHeight = 360
        };
        Windows.UI.Xaml.Automation.AutomationProperties.SetName(list, "People");

        var progress = new ProgressRing
        {
            IsActive = true,
            Width = 32,
            Height = 32,
            Margin = new Thickness(0, 12, 0, 12)
        };

        var status = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0),
            Visibility = Visibility.Collapsed
        };

        var content = new StackPanel();
        content.Children.Add(search);
        content.Children.Add(heading);
        content.Children.Add(progress);
        content.Children.Add(list);
        content.Children.Add(status);

        var dialog = new ContentDialog
        {
            Title = "New chat",
            Content = content,
            SecondaryButtonText = "Cancel"
        };

        void Show(IReadOnlyList<ChatRecipient> people, string emptyText)
        {
            shown.Clear();
            list.Items.Clear();
            foreach (var person in people ?? [])
            {
                shown.Add(person);
                list.Items.Add(string.IsNullOrWhiteSpace(person.Handle)
                    ? person.DisplayName
                    : $"{person.DisplayName}\n@{person.Handle.TrimStart('@')}");
            }

            status.Text = emptyText;
            status.Foreground = (Brush)Application.Current.Resources["SystemControlForegroundBaseMediumBrush"];
            status.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        void ShowError(string text)
        {
            status.Text = text;
            status.Foreground = (Brush)Application.Current.Resources["SystemControlErrorTextForegroundBrush"];
            status.Visibility = Visibility.Visible;
        }

        void SetBusy(bool busy)
        {
            progress.IsActive = busy;
            progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        }

        async Task ShowFollowersAsync()
        {
            heading.Text = "Your followers";
            if (followers is null)
            {
                SetBusy(true);
                try
                {
                    followers = (await chatService.FetchFollowersAsync(null, 50)).Recipients ?? [];
                }
                catch (Exception ex)
                {
                    followers = null;
                    Show([], null);
                    ShowError("Couldn't load followers: " + ex.Message);
                    return;
                }
                finally
                {
                    SetBusy(false);
                }
            }

            if (string.IsNullOrWhiteSpace(search.Text))
                Show(followers, "Search for someone to start a chat.");
        }

        list.ItemClick += (_, e) =>
        {
            var index = list.Items.IndexOf(e.ClickedItem);
            if (index < 0 || index >= shown.Count)
                return;

            result = shown[index];
            dialog.Hide();
        };

        search.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter || shown.Count == 0)
                return;

            e.Handled = true;
            result = shown[0];
            dialog.Hide();
        };

        search.TextChanged += async (_, _) =>
        {
            searchCts?.Cancel();
            var query = search.Text?.Trim();
            if (string.IsNullOrEmpty(query))
            {
                SetBusy(false);
                await ShowFollowersAsync();
                return;
            }

            var cts = searchCts = new CancellationTokenSource();
            try
            {
                await Task.Delay(250, cts.Token);
                heading.Text = "Search results";
                SetBusy(true);
                var people = await chatService.SearchRecipientsAsync(query, 25, cts.Token);
                if (cts.IsCancellationRequested)
                    return;

                Show(people, "No one found.");
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!cts.IsCancellationRequested)
                    ShowError("Couldn't search: " + ex.Message);
            }
            finally
            {
                if (searchCts == cts)
                    SetBusy(false);
            }
        };

        dialog.Opened += async (_, _) =>
        {
            search.Focus(FocusState.Programmatic);
            await ShowFollowersAsync();
        };

        await dialog.ShowAsync();
        searchCts?.Cancel();
        return result;
    }
}