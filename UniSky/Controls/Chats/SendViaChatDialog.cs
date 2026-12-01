using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using UniSky.Helpers;
using UniSky.Services;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace UniSky.Controls.Chats;

/// <summary>
/// Picks a conversation and sends a post to it as a chat message embed.
/// </summary>
internal static class SendViaChatDialog
{
    public static async Task ShowAsync(string postUri, string postCid)
    {
        if (string.IsNullOrEmpty(postUri) || string.IsNullOrEmpty(postCid))
            return;

        var chatService = ServiceContainer.Scoped.GetRequiredService<IChatService>();
        var protocolService = ServiceContainer.Scoped.GetRequiredService<IProtocolService>();
        var conversations = new List<ChatConversation>();

        var list = new ListView
        {
            SelectionMode = ListViewSelectionMode.Single,
            MaxHeight = 320
        };

        var progress = new ProgressRing
        {
            IsActive = true,
            Width = 32,
            Height = 32,
            Margin = new Thickness(0, 12, 0, 12)
        };

        var message = new TextBox
        {
            Header = "Message (optional)",
            PlaceholderText = "Add a message",
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MaxLength = 1000,
            Margin = new Thickness(0, 12, 0, 0)
        };

        var status = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0),
            Foreground = (Brush)Application.Current.Resources["SystemControlErrorTextForegroundBrush"],
            Visibility = Visibility.Collapsed
        };

        var content = new StackPanel();
        content.Children.Add(new TextBlock
        {
            Text = "Choose a conversation",
            Style = (Style)Application.Current.Resources["BaseTextBlockStyle"],
            Margin = new Thickness(0, 0, 0, 4)
        });
        content.Children.Add(progress);
        content.Children.Add(list);
        content.Children.Add(message);
        content.Children.Add(status);

        var dialog = new ContentDialog
        {
            Title = "Send via chat",
            Content = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            PrimaryButtonText = "Send",
            SecondaryButtonText = "Cancel",
            IsPrimaryButtonEnabled = false
        };

        list.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = list.SelectedIndex >= 0;

        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                if (list.SelectedIndex < 0 || list.SelectedIndex >= conversations.Count)
                {
                    args.Cancel = true;
                    return;
                }

                dialog.IsPrimaryButtonEnabled = false;
                status.Visibility = Visibility.Collapsed;

                var text = (message.Text ?? string.Empty).Trim().Replace("\r\n", "\n").Replace('\r', '\n');
                var facets = text.Length > 0
                    ? await FacetHelpers.ParseWithMentionsAsync(protocolService.Protocol, text)
                    : [];
                await chatService.SendMessageAsync(conversations[list.SelectedIndex].Id, text, facets, postUri, postCid);
            }
            catch (Exception ex)
            {
                args.Cancel = true;
                status.Text = "Couldn't send: " + ex.Message;
                status.Visibility = Visibility.Visible;
                dialog.IsPrimaryButtonEnabled = list.SelectedIndex >= 0;
            }
            finally
            {
                deferral.Complete();
            }
        };

        dialog.Opened += async (_, _) =>
        {
            try
            {
                var page = await chatService.FetchConversationsAsync(null, 50);
                foreach (var conversation in page.Conversations ?? [])
                {
                    conversations.Add(conversation);
                    list.Items.Add(string.IsNullOrWhiteSpace(conversation.Handle)
                        ? conversation.DisplayName
                        : $"{conversation.DisplayName}  @{conversation.Handle.TrimStart('@')}");
                }

                if (conversations.Count == 0)
                {
                    status.Text = "You don't have any conversations yet. Start one from the Chats page.";
                    status.Visibility = Visibility.Visible;
                }
            }
            catch (Exception ex)
            {
                status.Text = "Couldn't load conversations: " + ex.Message;
                status.Visibility = Visibility.Visible;
            }
            finally
            {
                progress.IsActive = false;
                progress.Visibility = Visibility.Collapsed;
            }
        };

        await dialog.ShowAsync();
    }
}
