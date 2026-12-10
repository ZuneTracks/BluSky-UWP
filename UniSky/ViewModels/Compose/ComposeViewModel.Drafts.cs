using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FishyFlip;
using FishyFlip.Lexicon.App.Bsky.Draft;
using FishyFlip.Lexicon.Com.Atproto.Repo;
using FishyFlip.Models;
using FishyFlip.Tools;
using Microsoft.Extensions.Logging;
using UniSky.Helpers;
using UniSky.Services.Navigation;
using UniSky.ViewModels.Posts;
using Windows.Security.ExchangeActiveSyncProvisioning;
using Windows.Storage;
using BskyDraft = FishyFlip.Lexicon.App.Bsky.Draft.Draft;

namespace UniSky.ViewModels.Compose;

/// <summary>
/// Drafts are stored on Bluesky (app.bsky.draft), so they show up on bsky.app too. Images and
/// videos can't be uploaded with a draft, so they're copied into local storage and referenced
/// by path, which means they only come back on the device that saved them.
/// </summary>
public partial class ComposeViewModel
{
    private const string DraftsFolderName = "Drafts";
    private const string DeviceIdSetting = "DraftsDeviceId";

    private string loadedDraftId;
    private List<string> loadedDraftFiles = [];

    // Media this device couldn't restore (e.g. saved on another device). Kept so re-saving
    // the draft here doesn't drop it.
    private List<DraftEmbedImage> unrestoredImages = [];
    private List<DraftEmbedVideo> unrestoredVideos = [];

    /// <summary>
    /// Drafts can't hold replies, so only new posts and quotes can be saved.
    /// </summary>
    public bool CanSaveDraft
        => ReplyTo == null;

    public void ReportError(Exception ex)
        => SetErrored(ex);

    /// <summary>
    /// Saves what's been written as a draft, updating the draft it came from if there is one.
    /// Returns <see langword="false"/> and shows the error if it fails.
    /// </summary>
    public async Task<bool> TrySaveDraftAsync()
    {
        SetErrored(null);
        using var loading = GetLoadingContext();
        try
        {
            var files = new List<string>();
            var post = new DraftPost { Text = Text ?? "" };

            if (AttachedFiles.Count > 0)
            {
                var root = await ApplicationData.Current.LocalFolder
                    .CreateFolderAsync(DraftsFolderName, CreationCollisionOption.OpenIfExists);
                var folder = await root.CreateFolderAsync(Guid.NewGuid().ToString("N"), CreationCollisionOption.GenerateUniqueName);

                foreach (var attachment in AttachedFiles)
                {
                    var copy = await attachment.StorageFile.CopyAsync(folder, attachment.StorageFile.Name, NameCollisionOption.GenerateUniqueName);
                    files.Add(copy.Path);
                    await DiagnosticLog.WriteAsync($"Draft save: copied {attachment.AttachmentType} '{attachment.StorageFile.Path}' to '{copy.Path}'");

                    var localRef = new DraftEmbedLocalRef(copy.Path);
                    if (attachment.AttachmentType == ComposeViewAttachmentType.Video)
                        (post.EmbedVideos ??= []).Add(new DraftEmbedVideo(localRef, attachment.AltText));
                    else
                        (post.EmbedImages ??= []).Add(new DraftEmbedImage(localRef, attachment.AltText));
                }
            }

            var hasImages = post.EmbedImages?.Count > 0;
            var hasVideo = post.EmbedVideos?.Count > 0;
            if (unrestoredImages.Count > 0 && !hasVideo)
            {
                var room = PostEmbedImagesViewModel.GridImages - (post.EmbedImages?.Count ?? 0);
                foreach (var image in unrestoredImages.Take(Math.Max(0, room)))
                    (post.EmbedImages ??= []).Add(image);
            }
            if (unrestoredVideos.Count > 0 && !hasImages && !hasVideo)
                post.EmbedVideos = [unrestoredVideos[0]];

            if (AttachedUri?.Url is Uri link)
                post.EmbedExternals = [new DraftEmbedExternal(link.ToString())];

            if (Quote?.View is { Uri: not null, Cid: not null } quoted)
                post.EmbedRecords = [new DraftEmbedRecord(new StrongRef(quoted.Uri, quoted.Cid))];

            var draft = new BskyDraft
            {
                DeviceId = GetDeviceId(),
                DeviceName = GetDeviceName(),
                Posts = [post]
            };

            var protocol = protocolService.Protocol;
            if (loadedDraftId != null)
            {
                (await protocol.UpdateDraftAsync(new DraftWithId { Id = loadedDraftId, Draft = draft })).HandleResult();
            }
            else
            {
                loadedDraftId = (await protocol.CreateDraftAsync(draft)).HandleResult()?.Id;
            }

            // The previous save's copies are no longer referenced.
            await DiagnosticLog.WriteAsync($"Draft save: id={loadedDraftId}, files={files.Count}, removing old copies: {string.Join(", ", loadedDraftFiles.Except(files))}");
            await DeleteLocalFilesAsync(loadedDraftFiles.Except(files));
            loadedDraftFiles = files;
            return true;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to save draft");
            SetErrored(ex);
            return false;
        }
    }

    /// <summary>
    /// Replaces what's in the composer with a saved draft.
    /// </summary>
    public async Task LoadDraftAsync(DraftView view)
    {
        var post = view?.Draft?.Posts?.FirstOrDefault();
        if (post == null)
            return;

        SetErrored(null);
        using var loading = GetLoadingContext();

        loadedDraftId = view.Id;
        loadedDraftFiles = [];
        unrestoredImages = [];
        unrestoredVideos = [];
        AttachedFiles.Clear();
        Quote = null;
        Text = "";

        var missing = 0;
        var media = (post.EmbedImages ?? []).Select(i => (i.LocalRef?.Path, i.Alt, (object)i))
            .Concat((post.EmbedVideos ?? []).Select(v => (v.LocalRef?.Path, v.Alt, (object)v)));
        await DiagnosticLog.WriteAsync($"Draft open: id={view.Id}, images={post.EmbedImages?.Count ?? 0}, videos={post.EmbedVideos?.Count ?? 0}");
        foreach (var (path, alt, original) in media)
        {
            try
            {
                await DiagnosticLog.WriteAsync($"Draft open: restoring '{path ?? "(no path)"}'");
                var file = await StorageFile.GetFileFromPathAsync(path);
                AddFile(file, false);
                AttachedFiles[AttachedFiles.Count - 1].AltText = alt;
                loadedDraftFiles.Add(path);
            }
            catch (Exception ex)
            {
                missing++;
                if (original is DraftEmbedImage image)
                    unrestoredImages.Add(image);
                else if (original is DraftEmbedVideo video)
                    unrestoredVideos.Add(video);
                await DiagnosticLog.WriteExceptionAsync($"Draft open: couldn't restore '{path ?? "(no path)"}'", ex);
            }
        }

        // Set after the media, so a link in the text doesn't become a card that blocks it.
        Text = post.Text ?? "";

        try
        {
            if (post.EmbedRecords?.FirstOrDefault()?.Record?.Uri is ATUri quoteUri)
            {
                var posts = (await protocolService.Protocol.Feed.GetPostsAsync([quoteUri])).HandleResult()?.Posts;
                if (posts?.FirstOrDefault() is { } quoted)
                    Quote = new PostViewModel((INavigationContext)null, quoted);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Couldn't load the quoted post for a draft");
        }

        if (missing > 0)
        {
            SetErrored(new InvalidOperationException(missing == 1
                ? "1 image or video couldn't be restored here. It may have been saved on another device, and will stay in the draft."
                : $"{missing} images or videos couldn't be restored here. They may have been saved on another device, and will stay in the draft."));
        }
    }

    /// <summary>
    /// Deletes a draft and any media it saved on this device.
    /// </summary>
    internal static async Task DeleteDraftAsync(ATProtocol protocol, DraftView view)
    {
        (await protocol.DeleteDraftAsync(view.Id)).HandleResult();

        var post = view.Draft?.Posts?.FirstOrDefault();
        var paths = (post?.EmbedImages ?? []).Select(i => i.LocalRef?.Path)
            .Concat((post?.EmbedVideos ?? []).Select(v => v.LocalRef?.Path));
        await DeleteLocalFilesAsync(paths);
    }

    /// <summary>
    /// Called once the post has gone out, so the draft it came from doesn't linger.
    /// </summary>
    private async Task DeleteLoadedDraftAsync()
    {
        if (loadedDraftId == null)
            return;

        try
        {
            (await protocolService.Protocol.DeleteDraftAsync(loadedDraftId).ConfigureAwait(false)).HandleResult();
            await DeleteLocalFilesAsync(loadedDraftFiles).ConfigureAwait(false);
            loadedDraftId = null;
            loadedDraftFiles = [];
            unrestoredImages = [];
            unrestoredVideos = [];
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Posted, but couldn't delete the draft");
        }
    }

    private static async Task DeleteLocalFilesAsync(IEnumerable<string> paths)
    {
        var draftsRoot = Path.Combine(ApplicationData.Current.LocalFolder.Path, DraftsFolderName);
        foreach (var path in paths.Where(p => !string.IsNullOrEmpty(p)).ToList())
        {
            // Only ever delete our own copies, never a file that came from elsewhere.
            if (!path.StartsWith(draftsRoot, StringComparison.OrdinalIgnoreCase))
                continue;

            try
            {
                var file = await StorageFile.GetFileFromPathAsync(path);
                var folder = await file.GetParentAsync();
                await file.DeleteAsync(StorageDeleteOption.PermanentDelete);

                if (folder != null && (await folder.GetItemsAsync(0, 1)).Count == 0)
                    await folder.DeleteAsync(StorageDeleteOption.PermanentDelete);
            }
            catch
            {
                // Already gone, or saved on another device.
            }
        }
    }

    private static string GetDeviceId()
    {
        var settings = ApplicationData.Current.LocalSettings.Values;
        if (settings[DeviceIdSetting] is not string id)
            settings[DeviceIdSetting] = id = Guid.NewGuid().ToString();
        return id;
    }

    private static string GetDeviceName()
    {
        try
        {
            var name = new EasClientDeviceInformation().FriendlyName;
            return string.IsNullOrWhiteSpace(name) ? "BluSky" : $"BluSky on {name}";
        }
        catch
        {
            return "BluSky";
        }
    }
}
