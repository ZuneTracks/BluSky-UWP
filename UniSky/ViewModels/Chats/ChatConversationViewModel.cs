using System;
using CommunityToolkit.Mvvm.ComponentModel;
using UniSky.Services;

namespace UniSky.ViewModels.Chats;

public sealed partial class ChatConversationViewModel : ObservableObject
{
    public ChatConversationViewModel(ChatConversation conversation)
    {
        Id = conversation.Id;
        DisplayName = conversation.DisplayName;
        Handle = conversation.Handle;
        Avatar = conversation.Avatar;
        Preview = conversation.LastMessage;
        Timestamp = conversation.LastMessageAt?.ToLocalTime().ToString("g") ?? string.Empty;
        UnreadCount = conversation.UnreadCount;
        OtherDid = conversation.OtherDid;
        IsMuted = conversation.IsMuted;
        IsRequest = conversation.IsRequest;
    }

    public string Id { get; }
    public string OtherDid { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MuteLabel))]
    private bool isMuted;

    [ObservableProperty]
    private bool isRequest;

    public string MuteLabel => IsMuted ? "Unmute conversation" : "Mute conversation";
    public string DisplayName { get; }
    public string Handle { get; }
    public string Avatar { get; }
    public string DisplayLabel => string.IsNullOrWhiteSpace(Handle)
        ? $"{DisplayName}: {Preview}"
        : $"{DisplayName} (@{Handle.TrimStart('@')}): {Preview}";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayLabel))]
    private string preview;

    [ObservableProperty]
    private string timestamp;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnreadMessages))]
    private long unreadCount;

    public bool HasUnreadMessages => UnreadCount > 0;

    public void Update(ChatConversation conversation, bool isOpen)
    {
        Preview = conversation.LastMessage;
        Timestamp = conversation.LastMessageAt?.ToLocalTime().ToString("g") ?? string.Empty;
        IsMuted = conversation.IsMuted;
        if (!isOpen)
            UnreadCount = conversation.UnreadCount;
    }

    public void UpdateLastMessage(ChatMessage message)
    {
        Preview = string.IsNullOrWhiteSpace(message.Text) && message.Embed is not null ? "Shared a post" : message.Text;
        Timestamp = message.SentAt?.ToLocalTime().ToString("g") ?? string.Empty;
    }
}
