using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FishyFlip;
using FishyFlip.Models;
using Microsoft.Extensions.Logging;
using UniSky.Navigation;
using UniSky.Services;
using UniSky.Services.Navigation;
using UniSky.Helpers;
using Windows.UI.Core;
using Windows.UI.Xaml;

namespace UniSky.ViewModels.Chats;

public sealed partial class ChatsPageViewModel : ViewModelBase
{
    private const int PageSize = 50;
    private const int MaxPageAttempts = 10;

    private readonly IChatService chatService;
    private readonly IProtocolService protocolService;
    private readonly ILogger<ChatsPageViewModel> logger;
    private readonly CoreDispatcher dispatcher = Window.Current.Dispatcher;
    private readonly SemaphoreSlim conversationsSemaphore = new(1, 1);
    private readonly SemaphoreSlim messagesSemaphore = new(1, 1);
    private readonly HashSet<string> conversationIds = [];
    private readonly HashSet<string> messageIds = [];
    private int loaded;
    private string conversationsCursor;
    private string messagesCursor;
    private bool conversationsExhausted;
    private bool messagesExhausted;
    private bool isFirstMessagesPage;

    public ChatsPageViewModel(
        INavigationContext navigation,
        IChatService chatService,
        IProtocolService protocolService,
        ILogger<ChatsPageViewModel> logger)
        : base(navigation)
    {
        this.chatService = chatService;
        this.protocolService = protocolService;
        this.logger = logger;
        Messages.CollectionChanged += (_, _) => UpdateMessageGrouping();
    }

    private static readonly TimeSpan MessageGroupGap = TimeSpan.FromMinutes(5);

    // Like bsky.app: a date divider per day, and consecutive messages from one sender within a few
    // minutes form a group with a single timestamp under its last message.
    private void UpdateMessageGrouping()
    {
        var today = DateTime.Now.Date;
        for (var i = 0; i < Messages.Count; i++)
        {
            var message = Messages[i];
            var previous = i > 0 ? Messages[i - 1] : null;
            var next = i + 1 < Messages.Count ? Messages[i + 1] : null;

            var date = message.SentAt?.ToLocalTime().Date;
            var newDay = date is not null && (previous is null || previous.SentAt?.ToLocalTime().Date != date);
            message.ShowDateDivider = newDay;
            message.DateDividerText = date is not { } d ? string.Empty
                : d == today ? "Today"
                : d == today.AddDays(-1) ? "Yesterday"
                : d.Year == today.Year ? d.ToString("dddd, MMMM d")
                : d.ToString("D");

            message.IsGroupStart = previous is null || newDay || !IsSameGroup(previous, message);
            message.ShowTimestamp = next is null || !IsSameGroup(message, next) ||
                (next.SentAt?.ToLocalTime().Date != date);
        }
    }

    private static bool IsSameGroup(ChatMessageViewModel first, ChatMessageViewModel second)
    {
        if (!string.Equals(first.SenderDid, second.SenderDid, StringComparison.Ordinal))
            return false;

        if (first.SentAt is not { } a || second.SentAt is not { } b)
            return true;

        return (b - a).Duration() <= MessageGroupGap;
    }

    public ObservableCollection<ChatConversationViewModel> Conversations { get; } = [];
    public ObservableCollection<ChatMessageViewModel> Messages { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedConversation))]
    [NotifyPropertyChangedFor(nameof(HasMoreMessages))]
    [NotifyPropertyChangedFor(nameof(CanSend))]
    private ChatConversationViewModel selectedConversation;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSend))]
    private string draft;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSend))]
    private bool isSending;

    [ObservableProperty]
    private string sendError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStartConversation))]
    private bool isStartingConversation;

    [ObservableProperty]
    private bool isConversationListEmpty;

    [ObservableProperty]
    private bool isMessagesEmpty;


    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowChats))]
    [NotifyPropertyChangedFor(nameof(EmptyListTitle))]
    [NotifyPropertyChangedFor(nameof(EmptyListMessage))]
    private bool showRequests;

    [ObservableProperty]
    private string requestsLabel = "Requests";

    public bool ShowChats => !ShowRequests;

    public string EmptyListTitle => ShowRequests ? "No message requests" : "No direct messages yet";
    public string EmptyListMessage => ShowRequests
        ? "Messages from people you don't follow will appear here."
        : "When a one-to-one conversation starts, it will appear here.";

    partial void OnShowRequestsChanged(bool value)
        => _ = SwitchInboxAsync();

    private async Task SwitchInboxAsync()
    {
        SelectedConversation = null;
        await dispatcher.RunAsync(CoreDispatcherPriority.Normal, Messages.Clear);
        await RefreshConversationsAsync(waitForLock: true).ConfigureAwait(false);
    }

    public bool HasSelectedConversation => SelectedConversation != null;
    public bool CanSend => HasSelectedConversation && !IsSending && !string.IsNullOrWhiteSpace(Draft);
    public bool CanStartConversation => !IsStartingConversation;
    public bool HasMoreConversations => !conversationsExhausted;
    public bool HasMoreMessages => HasSelectedConversation && !messagesExhausted;

    public async Task EnsureLoadedAsync()
    {
        if (Interlocked.Exchange(ref loaded, 1) != 0)
            return;

        await RefreshAsync().ConfigureAwait(false);
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        var selectedId = SelectedConversation?.Id;
        await RefreshConversationsAsync().ConfigureAwait(false);
        _ = UpdateRequestCountAsync();

        if (string.IsNullOrWhiteSpace(selectedId))
            return;

        var refreshedSelection = Conversations.FirstOrDefault(conversation => conversation.Id == selectedId);
        if (refreshedSelection is not null)
        {
            SelectedConversation = null;
            await SelectConversationAsync(refreshedSelection).ConfigureAwait(false);
        }
    }

    [RelayCommand]
    public Task LoadMoreConversationsAsync()
        => LoadConversationsAsync();

    [RelayCommand]
    public Task LoadMoreMessagesAsync()
        => LoadMessagesAsync();

    public Task StartConversationWithAsync(ChatRecipient recipient)
        => StartConversationCoreAsync(recipient?.Did);

    public void CloseConversation()
        => SelectedConversation = null;

    private async Task UpdateRequestCountAsync()
    {
        try
        {
            var page = await chatService.FetchRequestsAsync(null, 100).ConfigureAwait(false);
            var count = page.Conversations.Count;
            var label = count == 0
                ? "Requests"
                : $"Requests ({count}{(string.IsNullOrWhiteSpace(page.Cursor) ? "" : "+")})";
            await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => RequestsLabel = label);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Failed to fetch message requests");
        }
    }

    public async Task AcceptRequestAsync()
    {
        var conversation = SelectedConversation;
        if (conversation is null || !conversation.IsRequest)
            return;

        await chatService.AcceptConversationAsync(conversation.Id).ConfigureAwait(false);
        await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
        {
            conversation.IsRequest = false;
            RemoveConversationFromRequests(conversation);
        });
        _ = UpdateRequestCountAsync();
    }

    public async Task LeaveConversationAsync()
    {
        var conversation = SelectedConversation;
        if (conversation is null)
            return;

        await chatService.LeaveConversationAsync(conversation.Id).ConfigureAwait(false);
        await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
        {
            if (SelectedConversation?.Id == conversation.Id)
            {
                SelectedConversation = null;
                Messages.Clear();
            }

            RemoveConversation(conversation);
        });

        if (conversation.IsRequest)
            _ = UpdateRequestCountAsync();
    }

    public async Task ToggleMuteAsync()
    {
        var conversation = SelectedConversation;
        if (conversation is null)
            return;

        var muted = !conversation.IsMuted;
        await chatService.SetConversationMutedAsync(conversation.Id, muted).ConfigureAwait(false);
        await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => conversation.IsMuted = muted);
    }

    public void ViewProfile()
    {
        var did = SelectedConversation?.OtherDid;
        if (!string.IsNullOrWhiteSpace(did))
            Navigate(Routes.Profile(new ATDid(did)));
    }

    public void OpenEmbeddedPost(ChatMessageViewModel message)
    {
        if (message?.CanOpenEmbed == true)
            Navigate(Routes.Thread(new ATUri(message.Embed.Uri)));
    }

    public async Task BlockAsync()
    {
        var conversation = SelectedConversation;
        if (string.IsNullOrWhiteSpace(conversation?.OtherDid))
            return;

        await chatService.BlockAsync(conversation.OtherDid).ConfigureAwait(false);

        // blocking from a request also removes it, like Bluesky web
        if (conversation.IsRequest)
            await LeaveConversationAsync().ConfigureAwait(false);
    }

    public async Task ToggleReactionAsync(ChatMessageViewModel message, string emoji)
    {
        if (message is null || string.IsNullOrEmpty(emoji) || string.IsNullOrWhiteSpace(message.ConversationId))
            return;

        var add = !message.MyReactions.Contains(emoji);
        var updated = await chatService
            .SetReactionAsync(message.ConversationId, message.Id, emoji, add)
            .ConfigureAwait(false);
        if (updated is not null)
            await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => message.UpdateReactions(updated.Reactions));
    }

    public async Task DeleteMessageForSelfAsync(ChatMessageViewModel message)
    {
        if (message is null || string.IsNullOrWhiteSpace(message.ConversationId))
            return;

        await chatService.DeleteMessageForSelfAsync(message.ConversationId, message.Id).ConfigureAwait(false);
        await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
        {
            Messages.Remove(message);
            messageIds.Remove(message.Id);
            IsMessagesEmpty = Messages.Count == 0;
        });
    }

    public Task ReportMessageAsync(ChatMessageViewModel message, string reasonType, string details)
    {
        if (message is null || message.IsMine || string.IsNullOrWhiteSpace(message.ConversationId))
            return Task.CompletedTask;

        return chatService.ReportMessageAsync(message.SenderDid, message.ConversationId, message.Id, reasonType, details);
    }

    private void RemoveConversationFromRequests(ChatConversationViewModel conversation)
    {
        if (ShowRequests)
            RemoveConversation(conversation);
    }

    private void RemoveConversation(ChatConversationViewModel conversation)
    {
        var existing = Conversations.FirstOrDefault(item => item.Id == conversation.Id);
        if (existing is not null)
            Conversations.Remove(existing);
        conversationIds.Remove(conversation.Id);
        IsConversationListEmpty = Conversations.Count == 0;
    }

    public void ReportFailure(Exception exception)
        => SetErrored(exception);

    private async Task StartConversationCoreAsync(string recipient)
    {
        recipient = recipient?.Trim();
        if (string.IsNullOrWhiteSpace(recipient) || !await conversationsSemaphore.WaitAsync(0))
            return;

        try
        {
            IsStartingConversation = true;
            ClearError();

            var started = await chatService.StartDirectConversationAsync(recipient).ConfigureAwait(false);
            ChatConversationViewModel conversation = null;
            await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                conversation = Conversations.FirstOrDefault(item => item.Id == started.Id);
                if (conversation is not null)
                    return;

                conversation = new ChatConversationViewModel(started);
                conversationIds.Add(conversation.Id);
                Conversations.Insert(0, conversation);
                IsConversationListEmpty = false;
            });

            await SelectConversationAsync(conversation).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            SetErrored(exception);
        }
        finally
        {
            IsStartingConversation = false;
            conversationsSemaphore.Release();
        }
    }

    [RelayCommand]
    private async Task SendAsync()
    {
        var conversation = SelectedConversation;
        var text = Draft?.Trim();
        var currentUserDid = CurrentUserDid;
        if (conversation is null || string.IsNullOrWhiteSpace(text) || !await messagesSemaphore.WaitAsync(0))
            return;

        try
        {
            IsSending = true;
            SendError = null;
            await DiagnosticLog.WriteAsync($"Sending message to conversation {conversation.Id}.");

            var body = text.Replace("\r\n", "\n").Replace('\r', '\n');
            var facets = await FacetHelpers.ParseWithMentionsAsync(protocolService.Protocol, body).ConfigureAwait(false);
            var sent = await chatService.SendMessageAsync(conversation.Id, body, facets).ConfigureAwait(false);
            await DiagnosticLog.WriteAsync($"Message sent to conversation {conversation.Id}; updating the UI.");
            var message = new ChatMessageViewModel(sent, currentUserDid, conversation);
            await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                if (SelectedConversation?.Id != conversation.Id)
                    return;

                if (messageIds.Add(message.Id))
                    Messages.Add(message);
                IsMessagesEmpty = false;
                ConversationShown?.Invoke(this, EventArgs.Empty);

                conversation.UpdateLastMessage(sent);
                if (conversation.IsRequest)
                {
                    conversation.IsRequest = false;
                    RemoveConversationFromRequests(conversation);
                    _ = UpdateRequestCountAsync();
                }
                if (string.Equals(Draft?.Trim(), text, StringComparison.Ordinal))
                    Draft = string.Empty;
            });
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Failed to send a message to conversation {ConversationId}", conversation.Id);
            await DiagnosticLog.WriteExceptionAsync($"Sending message to conversation {conversation.Id} failed", exception);
            await dispatcher.RunAsync(CoreDispatcherPriority.Normal,
                () => SendError = "Message could not be sent. Please try again.");
        }
        finally
        {
            await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => IsSending = false);
            messagesSemaphore.Release();
        }
    }

    public async Task SelectConversationAsync(ChatConversationViewModel conversation)
    {
        if (conversation is null || SelectedConversation?.Id == conversation.Id)
            return;

        SelectedConversation = conversation;
        messagesCursor = null;
        messagesExhausted = false;
        isFirstMessagesPage = true;
        messageIds.Clear();
        IsMessagesEmpty = false;
        OnPropertyChanged(nameof(HasMoreMessages));

        await dispatcher.RunAsync(CoreDispatcherPriority.Normal, Messages.Clear);
        await LoadMessagesAsync().ConfigureAwait(false);
    }

    private async Task RefreshConversationsAsync(bool waitForLock = false)
    {
        if (waitForLock)
            await conversationsSemaphore.WaitAsync().ConfigureAwait(false);
        else if (!await conversationsSemaphore.WaitAsync(0))
            return;

        try
        {
            conversationsCursor = null;
            conversationsExhausted = false;
            conversationIds.Clear();
            IsConversationListEmpty = false;
            await dispatcher.RunAsync(CoreDispatcherPriority.Normal, Conversations.Clear);
            await LoadConversationsCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            conversationsSemaphore.Release();
        }
    }

    private async Task LoadConversationsAsync()
    {
        if (conversationsExhausted || !await conversationsSemaphore.WaitAsync(0))
            return;

        try
        {
            await LoadConversationsCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            conversationsSemaphore.Release();
        }
    }

    private async Task LoadConversationsCoreAsync()
    {
        using var loading = GetLoadingContext();
        ClearError();

        try
        {
            var added = 0;
            var requests = ShowRequests;
            for (var attempt = 0; !conversationsExhausted && added == 0 && attempt < MaxPageAttempts; attempt++)
            {
                var page = requests
                    ? await chatService.FetchRequestsAsync(conversationsCursor, PageSize).ConfigureAwait(false)
                    : await chatService.FetchConversationsAsync(conversationsCursor, PageSize).ConfigureAwait(false);
                conversationsCursor = page.Cursor;
                conversationsExhausted = string.IsNullOrWhiteSpace(conversationsCursor);

                var pageItems = page.Conversations
                    .Where(conversation => !string.IsNullOrWhiteSpace(conversation.Id) && conversationIds.Add(conversation.Id))
                    .Select(conversation => new ChatConversationViewModel(conversation))
                    .ToList();

                added += pageItems.Count;
                if (pageItems.Count > 0)
                    await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                    {
                        foreach (var item in pageItems)
                            Conversations.Add(item);
                    });
            }
        }
        catch (Exception exception)
        {
            SetErrored(exception);
        }
        finally
        {
            IsConversationListEmpty = Conversations.Count == 0;
            OnPropertyChanged(nameof(HasMoreConversations));
        }
    }

    private async Task LoadMessagesAsync()
    {
        var conversation = SelectedConversation;
        if (conversation is null || messagesExhausted || !await messagesSemaphore.WaitAsync(0))
            return;

        try
        {
            using var loading = GetLoadingContext();
            ClearError();

            var openingConversation = isFirstMessagesPage;
            var added = 0;
            for (var attempt = 0; !messagesExhausted && added == 0 && attempt < MaxPageAttempts; attempt++)
            {
                var page = await chatService.FetchMessagesAsync(conversation.Id, messagesCursor, PageSize).ConfigureAwait(false);
                if (SelectedConversation?.Id != conversation.Id)
                    return;

                messagesCursor = page.Cursor;
                messagesExhausted = string.IsNullOrWhiteSpace(messagesCursor);

                var pageItems = page.Messages
                    .Where(message => !string.IsNullOrWhiteSpace(message.Id) && messageIds.Add(message.Id))
                    .Select(message => new ChatMessageViewModel(message, CurrentUserDid, conversation))
                    .OrderBy(message => message.SentAt)
                    .ToList();

                added += pageItems.Count;
                if (pageItems.Count > 0)
                {
                    var insertAtBeginning = !isFirstMessagesPage;
                    await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                    {
                        if (insertAtBeginning)
                        {
                            for (var i = pageItems.Count - 1; i >= 0; i--)
                                Messages.Insert(0, pageItems[i]);
                        }
                        else
                        {
                            foreach (var item in pageItems)
                                Messages.Add(item);
                        }
                    });
                }

                isFirstMessagesPage = false;
            }

            IsMessagesEmpty = Messages.Count == 0;
            if (openingConversation && Messages.Count > 0)
                await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => ConversationShown?.Invoke(this, EventArgs.Empty));

            if (conversation.UnreadCount > 0)
                await MarkConversationReadAsync(conversation).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            SetErrored(exception);
        }
        finally
        {
            OnPropertyChanged(nameof(HasMoreMessages));
            messagesSemaphore.Release();
        }
    }

    private async Task MarkConversationReadAsync(ChatConversationViewModel conversation)
    {
        try
        {
            await chatService.MarkReadAsync(conversation.Id).ConfigureAwait(false);
            if (SelectedConversation?.Id == conversation.Id)
                await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => conversation.UnreadCount = 0);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Failed to mark conversation {ConversationId} as read", conversation.Id);
        }
    }

    /// <summary>
    /// Raised on the UI thread when a conversation opens or you send a message, so the page jumps to the latest.
    /// </summary>
    public event EventHandler ConversationShown;

    /// <summary>
    /// Raised on the UI thread when polling appends someone's new messages to the open conversation.
    /// </summary>
    public event EventHandler NewMessagesArrived;

    /// <summary>
    /// Picks up new messages in the open conversation without reloading it.
    /// </summary>
    public async Task PollMessagesAsync()
    {
        var conversation = SelectedConversation;
        if (conversation is null || isFirstMessagesPage || !await messagesSemaphore.WaitAsync(0))
            return;

        try
        {
            var page = await chatService.FetchMessagesAsync(conversation.Id, null, 30).ConfigureAwait(false);
            var currentUserDid = CurrentUserDid;
            var fetched = page.Messages
                .Where(message => !string.IsNullOrWhiteSpace(message.Id))
                .GroupBy(message => message.Id)
                .ToDictionary(group => group.Key, group => group.First());
            var arrived = fetched.Values
                .Where(message => !messageIds.Contains(message.Id))
                .OrderBy(message => message.SentAt)
                .ToList();

            var fromOthers = false;
            await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                if (SelectedConversation?.Id != conversation.Id)
                    return;

                foreach (var existing in Messages)
                {
                    if (existing.Id is not null && fetched.TryGetValue(existing.Id, out var latest))
                        existing.UpdateReactions(latest.Reactions);
                }

                var added = 0;
                foreach (var message in arrived)
                {
                    if (!messageIds.Add(message.Id))
                        continue;

                    Messages.Add(new ChatMessageViewModel(message, currentUserDid, conversation));
                    fromOthers |= !string.Equals(message.SenderDid, currentUserDid, StringComparison.Ordinal);
                    added++;
                }

                if (added == 0)
                    return;

                conversation.UpdateLastMessage(arrived[arrived.Count - 1]);
                IsMessagesEmpty = false;
                NewMessagesArrived?.Invoke(this, EventArgs.Empty);
            });

            if (fromOthers)
                await MarkConversationReadAsync(conversation).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Failed to poll messages for conversation {ConversationId}", conversation.Id);
        }
        finally
        {
            messagesSemaphore.Release();
        }
    }

    /// <summary>
    /// Updates previews, unread counts and order of the first page of conversations in place.
    /// </summary>
    public async Task PollConversationsAsync()
    {
        if (Volatile.Read(ref loaded) == 0 || !await conversationsSemaphore.WaitAsync(0))
            return;

        try
        {
            var requests = ShowRequests;
            var page = requests
                ? await chatService.FetchRequestsAsync(null, PageSize).ConfigureAwait(false)
                : await chatService.FetchConversationsAsync(null, PageSize).ConfigureAwait(false);

            await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                if (ShowRequests != requests)
                    return;

                var index = 0;
                foreach (var conversation in page.Conversations)
                {
                    if (string.IsNullOrWhiteSpace(conversation.Id))
                        continue;

                    var existing = Conversations.FirstOrDefault(item => item.Id == conversation.Id);
                    if (existing is null)
                    {
                        if (!conversationIds.Add(conversation.Id))
                            continue;
                        Conversations.Insert(Math.Min(index, Conversations.Count), new ChatConversationViewModel(conversation));
                    }
                    else
                    {
                        existing.Update(conversation, isOpen: SelectedConversation?.Id == existing.Id);
                        var current = Conversations.IndexOf(existing);
                        if (current != index && index < Conversations.Count)
                            Conversations.Move(current, index);
                    }

                    index++;
                }

                IsConversationListEmpty = Conversations.Count == 0;
            });
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Failed to poll conversations");
        }
        finally
        {
            conversationsSemaphore.Release();
        }

        _ = UpdateRequestCountAsync();
    }

    private string CurrentUserDid => protocolService.Protocol.Session?.Did?.ToString();

    private void ClearError()
        => syncContext.Post(_ => Error = null, null);
}
