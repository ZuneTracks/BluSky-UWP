using System;
using System.Collections.Generic;
using System.Linq;
using System.Security;
using System.Threading.Tasks;
using FishyFlip;
using FishyFlip.Lexicon.App.Bsky.Feed;
using Microsoft.Extensions.Logging;
using UniSky.Models;
using UniSky.Models.Notifications;
using UniSky.Services;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;
using Notification = FishyFlip.Lexicon.App.Bsky.Notification.Notification;

namespace UniSky.Background;

/// <summary>
/// Cycles the most recent mentions, replies, quotes and likes of your posts
/// through the live tile. Live tiles only exist on Windows 10 and Windows 10 Mobile.
/// </summary>
internal sealed class MentionTileUpdater
{
    private const string LastTileKey = "MentionTile_v1_LastCids";
    private const int FetchLimit = 20;
    private const int MaxTiles = 5;

    private static readonly string[] HiddenLabels = ["!hide", "!takedown"];

    private readonly ISettingsService settings;
    private readonly ILogger logger;
    private static readonly string[] TileReasons = [.. NotificationReasons.MentionsOnly, NotificationReasons.Like];

    private readonly List<(Notification Notification, SessionModel Session, string Text)> mentions = [];
    private bool anyFetched;

    public MentionTileUpdater(ISettingsService settings, ILogger logger)
    {
        this.settings = settings;
        this.logger = logger;
    }

    public async Task CollectAsync(ATProtocol protocol, SessionModel session)
    {
        try
        {
            var response = (await protocol.Notification
                .ListNotificationsAsync(reasons: TileReasons.ToList(), limit: FetchLimit)
                .ConfigureAwait(false))
                .HandleResult();

            var notifications = (response?.Notifications ?? [])
                .Where(n => n?.IndexedAt is not null && n.Cid is not null && n.Author is not null && !IsHidden(n))
                .ToList();

            // A like only points at the liked post, so fetch those posts for their text.
            var likedPosts = await GetLikedPostTextsAsync(protocol, notifications).ConfigureAwait(false);

            foreach (var notification in notifications)
            {
                if (notification.Reason == NotificationReasons.Like)
                {
                    if (notification.ReasonSubject is not null &&
                        likedPosts.TryGetValue(notification.ReasonSubject.ToString(), out var likedText))
                        mentions.Add((notification, session, likedText));
                }
                else if (notification.Record is Post post)
                {
                    mentions.Add((notification, session, post.Text));
                }
            }

            anyFetched = true;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to fetch mentions for the live tile for {Did}", session.DID);
        }
    }

    public void Apply(bool showAccount)
    {
        // If every account failed (e.g. offline), keep showing what's already there.
        if (!anyFetched)
            return;

        try
        {
            var latest = mentions
                .OrderByDescending(m => m.Notification.IndexedAt.Value)
                .Take(MaxTiles)
                .ToList();

            // Only touch the tile when something changed, so it doesn't restart its animation every run.
            var signature = string.Join(",", latest.Select(m => m.Notification.Cid.ToString()));
            if (settings.TryRead<string>(LastTileKey, out var previous) && previous == signature)
                return;

            var updater = TileUpdateManager.CreateTileUpdaterForApplication();
            updater.EnableNotificationQueue(true);
            updater.Clear();

            // The queue shows the most recently added first, so add oldest first.
            for (var i = latest.Count - 1; i >= 0; i--)
            {
                var (notification, session, text) = latest[i];
                var xml = new XmlDocument();
                xml.LoadXml(BuildTileXml(notification, text, showAccount ? session.Handle : null));

                var cid = notification.Cid.ToString();
                updater.Update(new TileNotification(xml)
                {
                    Tag = cid.Length > 16 ? cid.Substring(cid.Length - 16) : cid
                });
            }

            settings.Save(LastTileKey, signature);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to update the live tile");
        }
    }

    private async Task<Dictionary<string, string>> GetLikedPostTextsAsync(ATProtocol protocol, List<Notification> notifications)
    {
        var texts = new Dictionary<string, string>();
        var uris = notifications
            .Where(n => n.Reason == NotificationReasons.Like && NotificationTypes.IsPostSubject(n.ReasonSubject))
            .Select(n => n.ReasonSubject)
            .GroupBy(u => u.ToString())
            .Select(g => g.First())
            .Take(25)
            .ToList();

        if (uris.Count == 0)
            return texts;

        try
        {
            var result = (await protocol.Feed.GetPostsAsync(uris).ConfigureAwait(false)).HandleResult();
            foreach (var post in result?.Posts ?? [])
            {
                if (post?.Uri is not null && post.Record is Post record)
                    texts[post.Uri.ToString()] = record.Text;
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to fetch liked posts for the live tile");
        }

        return texts;
    }

    /// <summary>
    /// Puts the tile back to the plain logo, e.g. when nobody is signed in.
    /// </summary>
    public static void Clear(ISettingsService settings)
    {
        TileUpdateManager.CreateTileUpdaterForApplication().Clear();
        settings.TryDelete(LastTileKey);
    }

    private static string BuildTileXml(Notification notification, string postText, string accountHandle)
    {
        var author = notification.Author;
        var handle = "@" + author.Handle;
        var name = Escape(!string.IsNullOrWhiteSpace(author.DisplayName) ? author.DisplayName : handle);
        var text = Escape(postText?.Trim() ?? "");
        var caption = Escape(notification.Reason switch
        {
            NotificationReasons.Reply => "replied",
            NotificationReasons.Quote => "quoted you",
            NotificationReasons.Like => "liked your post",
            _ => "mentioned you",
        } + (string.IsNullOrEmpty(accountHandle) ? "" : " · @" + accountHandle));

        var avatar = GetAvatar(author.Avatar);
        var image = avatar == null ? "" : $"<image src=\"{Escape(avatar)}\" hint-crop=\"circle\"/>";
        var peek = avatar == null ? "" : $"<image placement=\"peek\" src=\"{Escape(avatar)}\" hint-crop=\"circle\"/>";

        string Details(int lines) =>
            $"<text hint-style=\"base\">{name}</text>" +
            $"<text hint-style=\"captionSubtle\">{caption}</text>" +
            $"<text hint-style=\"captionSubtle\" hint-wrap=\"true\" hint-maxLines=\"{lines}\">{text}</text>";

        var withAvatar = avatar == null
            ? (Func<int, string>)Details
            : lines => "<group>" +
                       $"<subgroup hint-weight=\"25\">{image}</subgroup>" +
                       $"<subgroup>{Details(lines)}</subgroup>" +
                       "</group>";

        return "<tile><visual branding=\"name\">" +
               $"<binding template=\"TileMedium\">{peek}" +
               $"<text hint-style=\"caption\">{name}</text>" +
               $"<text hint-style=\"captionSubtle\" hint-wrap=\"true\" hint-maxLines=\"3\">{text}</text>" +
               "</binding>" +
               $"<binding template=\"TileWide\">{withAvatar(3)}</binding>" +
               $"<binding template=\"TileLarge\">{withAvatar(9)}</binding>" +
               "</visual></tile>";
    }

    private static string GetAvatar(string avatar)
    {
        if (string.IsNullOrEmpty(avatar))
            return null;

        // tiles download remote images themselves and reject large ones, so use the small version
        avatar = avatar.Replace("/img/avatar/plain/", "/img/avatar_thumbnail/plain/");
        return Uri.TryCreate(avatar, UriKind.Absolute, out var uri) ? uri.ToString() : null;
    }

    private static bool IsHidden(Notification notification)
        => notification.Author?.Labels?.Any(l => l?.Val is not null && HiddenLabels.Contains(l.Val)) == true;

    private static string Escape(string value)
        => SecurityElement.Escape(value ?? "");
}
