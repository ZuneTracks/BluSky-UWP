using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FishyFlip;
using FishyFlip.Lexicon;
using FishyFlip.Lexicon.App.Bsky.Actor;
using FishyFlip.Lexicon.App.Bsky.Embed;
using FishyFlip.Lexicon.App.Bsky.Feed;
using FishyFlip.Lexicon.Com.Atproto.Repo;
using FishyFlip.Models;
using FishyFlip.Tools;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UniSky.Extensions;
using UniSky.Helpers;
using UniSky.Helpers.Interop;
using UniSky.Services;
using UniSky.ViewModels.Posts;
using Windows.ApplicationModel.DataTransfer;
using Windows.ApplicationModel.Resources;
using Windows.Media.Capture;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;

namespace UniSky.ViewModels.Compose;

public record ComposeSheetOptions(PostViewModel ReplyTo, PostViewModel Quote);

public partial class ComposeViewModel : ViewModelBase
{
    // Bluesky's video limits: 100 MB and three minutes, in these containers.
    private static readonly string[] VIDEO_FILE_EXTENSIONS = [".mp4", ".mov", ".webm", ".mpeg", ".mpg"];
    private const ulong MaxVideoBytes = 100UL * 1024 * 1024;
    private static readonly TimeSpan MaxVideoDuration = TimeSpan.FromMinutes(3);

    private static readonly string[] IMAGE_FILE_EXTENSIONS =
        [".jpg", ".jpeg", ".jfif", ".png", ".gif", ".webp", ".avif", ".tiff"];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanPost))]
    [NotifyPropertyChangedFor(nameof(Characters))]
    [NotifyPropertyChangedFor(nameof(IsDirty))]
    private string _text;
    [ObservableProperty]
    private string _avatarUrl;
    [ObservableProperty]
    private int maxCharacters;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReply))]
    private PostViewModel replyTo;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasQuote))]
    private PostViewModel quote;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanPost))]
    [NotifyPropertyChangedFor(nameof(IsDirty))]
    private ComposeViewLinkCardViewModel attachedUri;

    private readonly ResourceLoader resources;
    private readonly IProtocolService protocolService;
    private readonly ICdnUrlService urlService;
    private readonly IImageCompressionService compressionService;
    private readonly ILogger<ComposeViewModel> logger;

    // TODO: this but better
    public bool IsDirty
        => (!string.IsNullOrEmpty(Text) || HasAttachments || AttachedUri != null);
    // TODO: ditto
    public bool CanPost
        => (!string.IsNullOrEmpty(Text) || HasAttachments || AttachedUri != null) &&
            Text.Length <= 300 &&
            AttachedUri?.IsLoading != true &&
            !AttachedFiles.Any(a => a.IsLoading || a.IsErrored);

    public int Characters
        => Text?.Length ?? 0;
    public bool HasReply
        => ReplyTo != null;
    public bool HasQuote
        => Quote != null;

    public ObservableCollection<ComposeViewAttachmentViewModel> AttachedFiles { get; }

    public bool HasAttachments
        => AttachedFiles.Count > 0;

    public IOverlayController SheetController { get; }

    public ComposeViewModel(IOverlayController sheetController,
                            IProtocolService protocolService,
                            IImageCompressionService compressionService,
                            ICdnUrlService urlService,
                            ILogger<ComposeViewModel> logger,
                            ComposeSheetOptions options = null)
    {
        this.protocolService = protocolService;
        this.logger = logger;
        this.SheetController = sheetController;
        this.compressionService = compressionService;
        this.urlService = urlService;
        this.resources = ResourceLoader.GetForCurrentView();

        this.Text = "";
        this.ReplyTo = options?.ReplyTo;
        this.Quote = options?.Quote;
        this.MaxCharacters = 300;
        this.AttachedFiles = [];
        this.AttachedFiles.CollectionChanged += (o, ev) =>
        {
            this.SetErrored(null);
            this.OnPropertyChanged(nameof(HasAttachments));
            this.OnPropertyChanged(nameof(CanPost));
        };
        Task.Run(LoadAsync);
    }

    partial void OnTextChanged(string value)
    {
        if (AttachedFiles != null && AttachedFiles.Count != 0)
            return;

        Uri attachedUri = null;
        var matches = Regex.Matches(value, @"(https?://[^\s]+)");
        foreach (Match match in matches)
        {
            if (!Uri.TryCreate(match.Value, UriKind.Absolute, out var uri))
                continue;

            attachedUri = uri;
            break;
        }

        if (attachedUri != null)
        {
            if (AttachedUri != null)
            {
                if (AttachedUri.Url == attachedUri)
                    return;

                AttachedUri.Dispose();
            }

            AttachedUri = new ComposeViewLinkCardViewModel(this, attachedUri);
        }
        else
        {
            AttachedUri?.Dispose();
            AttachedUri = null;
        }
    }


    private async Task LoadAsync()
    {
        using var loading = this.GetLoadingContext();

        var protocol = protocolService.Protocol;

        try
        {
            var profile = (await protocol.GetProfileAsync(protocol.AuthSession.Session.Did)
                .ConfigureAwait(false))
                .HandleResult();

            AvatarUrl = urlService.ProcessCdnUrl(profile.Avatar);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to fetch user info!");
            this.SetErrored(ex);
        }
    }

    [RelayCommand]
    public async Task PostAsync()
    {
        this.SetErrored(null);
        using var ctx = this.GetLoadingContext();

        var protocol = protocolService.Protocol;

        try
        {
            var text = Text;
            // todo: text processing step, for now, normalise newlines
            text = text.Replace("\r\n", "\n")
                       .Replace('\r', '\n');

            var handles = FacetHelpers.HandlesForMentions(text);

            ProfileViewDetailed[] profiles = [];
            if (handles.Length > 0)
            {
                var feedProfiles = (await protocol.Actor.GetProfilesAsync([.. handles.Cast<ATIdentifier>()])
                    .ConfigureAwait(false))
                    .HandleResult();

                profiles = [.. feedProfiles.Profiles];
            }

            var facets = FacetHelpers.Parse(text, profiles);
            var replyRef = await GetReplyDefAsync()
                .ConfigureAwait(false);
            var embed = await CreateEmbedAsync()
                .ConfigureAwait(false);

            var postModel = new Post(text, reply: replyRef, embed: embed, facets: [.. facets], tags: ["unisky"]);
            var post = (await protocolService.Protocol.CreatePostAsync(postModel)
                .ConfigureAwait(false))
                .HandleResult();

            await DeleteLoadedDraftAsync()
                .ConfigureAwait(false);

            Text = "";
            syncContext.Post(async () =>
            {
                AttachedFiles.Clear();
                await Hide();
            });
        }
        catch (Exception ex)
        {
            this.SetErrored(ex);
        }
    }

    private async Task<ATObject> CreateEmbedAsync()
    {
        if (Quote != null)
        {
            var embedRecord = new EmbedRecord(new StrongRef(Quote.View.Uri, Quote.View.Cid));
            var mediaEmbed = await CreateMediaEmbedAsync();
            if (mediaEmbed == null)
                return embedRecord;

            return new RecordWithMedia(embedRecord, mediaEmbed);
        }

        return await CreateMediaEmbedAsync();
    }

    private async Task<ATObject> CreateMediaEmbedAsync()
    {
        if (AttachedUri != null)
        {
            var card = AttachedUri;
            if (card.ThumbnailBitmap != null)
            {
                using var memoryStream = new InMemoryRandomAccessStream();

                var image = await compressionService.CompressSoftwareBitmapAsync(card.ThumbnailBitmap, memoryStream);
                memoryStream.Seek(0);

                using var content = new StreamContent(memoryStream.AsStream());
                content.Headers.ContentType = new MediaTypeHeaderValue(image.ContentType);

                var blob = (await protocolService.Protocol.UploadBlobAsync(content)
                    .ConfigureAwait(false))
                    .HandleResult();

                var external = new EmbedExternal()
                {
                    External = new External(card.Url.ToString(), card.Title, card.Description, blob.Blob)
                };

                return external;
            }

            return null;
        }

        var video = AttachedFiles.FirstOrDefault(f => f.AttachmentType == ComposeViewAttachmentType.Video);
        if (video != null)
            return await UploadVideoEmbedAsync(video)
                .ConfigureAwait(false);

        return await UploadImageEmbedAsync()
            .ConfigureAwait(false);
    }

    private static readonly Uri VideoServiceUri = new("https://video.bsky.app");
    private static readonly TimeSpan VideoProcessingTimeout = TimeSpan.FromMinutes(10);

    private async Task<ATObject> UploadVideoEmbedAsync(ComposeViewAttachmentViewModel video)
    {
        var blob = await UploadVideoBlobAsync(video)
            .ConfigureAwait(false);

        var aspectRatio = video.Width > 0 && video.Height > 0
            ? new AspectRatio(video.Width, video.Height)
            : null;
        var alt = string.IsNullOrWhiteSpace(video.AltText) ? null : video.AltText;

        return new EmbedVideo(blob, null, alt, aspectRatio, null);
    }

    private async Task<Blob> UploadVideoBlobAsync(ComposeViewAttachmentViewModel video)
    {
        var contentType = string.IsNullOrEmpty(video.ContentType) ? "video/mp4" : video.ContentType;

        string serviceToken = null;
        try
        {
            serviceToken = await GetVideoServiceTokenAsync()
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Couldn't get a video service token, uploading the video straight to the PDS.");
        }

        if (serviceToken == null)
        {
            // Bluesky's "simple method": the video only gets processed once the post is in the
            // firehose, so it won't play for a while after posting.
            using var stream = await video.StorageFile.OpenStreamForReadAsync()
                .ConfigureAwait(false);
            using var content = new StreamContent(stream);
            content.Headers.ContentType = new MediaTypeHeaderValue(contentType);

            return (await protocolService.Protocol.UploadBlobAsync(content)
                .ConfigureAwait(false))
                .HandleResult()
                .Blob;
        }

        var jobId = await SendToVideoServiceAsync(video, contentType, serviceToken)
            .ConfigureAwait(false);
        return await WaitForProcessedVideoAsync(jobId)
            .ConfigureAwait(false);
    }

    // The service token's audience is the account's PDS, which may differ from the host we talk to.
    private async Task<string> GetVideoServiceTokenAsync()
    {
        var protocol = protocolService.Protocol;
        var pdsEndpoint = protocol.Session?.DidDoc?.Service?
            .FirstOrDefault(s => s.Id?.EndsWith("#atproto_pds", StringComparison.Ordinal) == true)?
            .ServiceEndpoint;
        var pdsHost = Uri.TryCreate(pdsEndpoint, UriKind.Absolute, out var pdsUri)
            ? pdsUri.Host
            : protocol.BaseAddress?.Host;
        if (string.IsNullOrEmpty(pdsHost))
            return null;

        var expiry = (int)DateTimeOffset.UtcNow.AddMinutes(30).ToUnixTimeSeconds();
        var auth = (await protocol.Server.GetServiceAuthAsync(new ATDid("did:web:" + pdsHost), expiry, "com.atproto.repo.uploadBlob")
            .ConfigureAwait(false))
            .HandleResult();

        return string.IsNullOrEmpty(auth?.Token) ? null : auth.Token;
    }

    private async Task<string> SendToVideoServiceAsync(ComposeViewAttachmentViewModel video, string contentType, string serviceToken)
    {
        var did = protocolService.Protocol.Session?.Did?.ToString()
            ?? throw new InvalidOperationException("You must be signed in to post a video.");
        var url = new Uri(VideoServiceUri,
            "/xrpc/app.bsky.video.uploadVideo?did=" + Uri.EscapeDataString(did) +
            "&name=" + Uri.EscapeDataString(video.StorageFile.Name));

        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
        using var stream = await video.StorageFile.OpenStreamForReadAsync()
            .ConfigureAwait(false);
        using var content = new StreamContent(stream);
        content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        content.Headers.ContentLength = stream.Length;

        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", serviceToken);
        request.Headers.UserAgent.TryParseAdd(Constants.UserAgent);

        using var response = await http.SendAsync(request)
            .ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync()
            .ConfigureAwait(false);

        string jobId = null, message = null;
        try
        {
            using var json = System.Text.Json.JsonDocument.Parse(body);
            var root = json.RootElement;
            var status = root.TryGetProperty("jobStatus", out var nested) ? nested : root;
            if (status.TryGetProperty("jobId", out var id))
                jobId = id.GetString();
            if (root.TryGetProperty("message", out var msg))
                message = msg.GetString();
            else if (status.TryGetProperty("message", out var statusMsg))
                message = statusMsg.GetString();
        }
        catch (System.Text.Json.JsonException) { }

        // "already_exists" comes back as an error but still carries the job, whose status has the blob.
        if (!string.IsNullOrEmpty(jobId))
            return jobId;

        throw new InvalidOperationException(string.IsNullOrWhiteSpace(message)
            ? $"Couldn't upload the video ({(int)response.StatusCode})."
            : "Couldn't upload the video: " + message);
    }

    private async Task<Blob> WaitForProcessedVideoAsync(string jobId)
    {
        using var videoService = new ATProtocolBuilder()
            .WithInstanceUrl(VideoServiceUri)
            .WithUserAgent(Constants.UserAgent)
            .Build();

        var deadline = DateTime.UtcNow + VideoProcessingTimeout;
        while (DateTime.UtcNow < deadline)
        {
            var status = (await videoService.Video.GetJobStatusAsync(jobId)
                .ConfigureAwait(false))
                .HandleResult()?
                .JobStatus;

            if (status?.Blob != null)
                return status.Blob;

            if (status?.State == "JOB_STATE_FAILED")
                throw new InvalidOperationException("Bluesky couldn't process the video" +
                    (string.IsNullOrWhiteSpace(status.Message ?? status.Error) ? "." : ": " + (status.Message ?? status.Error)));

            await Task.Delay(1500)
                .ConfigureAwait(false);
        }

        throw new TimeoutException("Bluesky took too long to process the video. Try again later.");
    }
    private async Task<ATObject> UploadImageEmbedAsync()
    {
        EmbedImages embed = null;
        foreach (var image in this.AttachedFiles.Where(f => f.AttachmentType == ComposeViewAttachmentType.Image))
        {
            var properties = await image.StorageFile.GetBasicPropertiesAsync()
                .AsTask().ConfigureAwait(false);

            if (properties.Size > 2_000_000)
            {
                var e = new InvalidOperationException("Attached image is too large!");
                image.SetErrored(e);
                throw e;// useless, bad, awful, ideally never happens
            }

            using var stream = await image.StorageFile.OpenStreamForReadAsync()
                .ConfigureAwait(false);
            using var content = new StreamContent(stream);
            content.Headers.ContentType = new MediaTypeHeaderValue(image.ContentType);

            var blob = (await protocolService.Protocol.UploadBlobAsync(content)
                .ConfigureAwait(false))
                .HandleResult();

            embed ??= new EmbedImages([]);
            embed.Images.Add(new Image(blob.Blob, image.AltText, new AspectRatio(image.Width, image.Height)));
        }

        return embed;
    }

    [RelayCommand]
    private async Task Hide()
    {
        await this.SheetController.TryHideAsync();
    }

    [RelayCommand]
    private async Task AddPhotoAsync()
    {
        try
        {
            this.SetErrored(null);

            var picker = new FileOpenPicker
            {
                SuggestedStartLocation = PickerLocationId.PicturesLibrary,
                CommitButtonText = resources.GetString("UploadToBluesky"),
                ViewMode = PickerViewMode.Thumbnail
            };

            foreach (var type in IMAGE_FILE_EXTENSIONS)
                picker.FileTypeFilter.Add(type);

            var files = await picker.PickMultipleFilesAsync();
            foreach (var file in files)
            {
                AddFile(file, false);
            }
        }
        catch (Exception ex)
        {
            this.SetErrored(ex);
        }
    }

    [RelayCommand]
    private async Task AddVideoAsync()
    {
        try
        {
            this.SetErrored(null);

            var picker = new FileOpenPicker
            {
                SuggestedStartLocation = PickerLocationId.VideosLibrary,
                CommitButtonText = resources.GetString("UploadToBluesky"),
                ViewMode = PickerViewMode.Thumbnail
            };

            foreach (var type in VIDEO_FILE_EXTENSIONS)
                picker.FileTypeFilter.Add(type);

            var file = await picker.PickSingleFileAsync();
            if (file == null)
                return;

            var basic = await file.GetBasicPropertiesAsync();
            if (basic.Size > MaxVideoBytes)
                throw new InvalidOperationException("Videos must be 100 MB or smaller.");

            var videoProperties = await file.Properties.GetVideoPropertiesAsync();
            if (videoProperties.Duration > MaxVideoDuration)
                throw new InvalidOperationException("Videos must be 3 minutes or shorter.");

            AddFile(file, false);
        }
        catch (Exception ex)
        {
            this.SetErrored(ex);
        }
    }

    [RelayCommand]
    private async Task TakePhotoAsync()
    {
        try
        {
            this.SetErrored(null);

            var picker = new CameraCaptureUI();
            picker.PhotoSettings.Format = CameraCaptureUIPhotoFormat.Jpeg;
            picker.PhotoSettings.AllowCropping = false;

            var file = await picker.CaptureFileAsync(CameraCaptureUIMode.Photo);
            AddFile(file, false);
        }
        catch (Exception ex)
        {
            this.SetErrored(ex);
        }
    }

    private async Task<ReplyRefDef> GetReplyDefAsync()
    {
        ReplyRefDef replyRef = null;
        if (ReplyTo == null)
            return replyRef;

        var replyPost = ReplyTo.View;
        var replyRecord = (await protocolService.Protocol.GetRecordAsync(replyPost.Uri.Did, replyPost.Uri.Collection, replyPost.Uri.Rkey, replyPost.Cid)
            .ConfigureAwait(false))
            .HandleResult();

        if (replyRecord.Value is not Post replyPostFetched)
            throw new InvalidOperationException(resources.GetString("E_ReplyToNonPost"));

        var replyPostReplyDef = replyPostFetched.Reply;

        replyRef = new ReplyRefDef()
        {
            Root = replyPostReplyDef?.Root ?? new StrongRef() { Uri = replyPost.Uri, Cid = replyPost.Cid },
            Parent = new StrongRef() { Uri = replyPost.Uri, Cid = replyPost.Cid }
        };

        return replyRef;
    }

    internal bool HandlePaste()
    {
        var dataPackageView = Clipboard.GetContent();
        if (dataPackageView.Contains(StandardDataFormats.StorageItems) ||
            dataPackageView.Contains(StandardDataFormats.Bitmap) ||
            dataPackageView.Contains("DeviceIndependentBitmapV5"))
        {
            _ = DoPasteAsync(dataPackageView);
            return true;
        }

        return false;
    }

    internal bool HandleDrop(DataPackageView dataPackageView)
    {
        if (dataPackageView.Contains(StandardDataFormats.StorageItems) ||
            dataPackageView.Contains(StandardDataFormats.Bitmap) ||
            dataPackageView.Contains("DeviceIndependentBitmapV5"))
        {
            _ = DoPasteAsync(dataPackageView);
            return true;
        }

        return false;
    }

    private async Task DoPasteAsync(DataPackageView dataPackageView)
    {
        try
        {
            this.SetErrored(null);
            if (dataPackageView.Contains("DeviceIndependentBitmapV5"))
            {
                var data = (IRandomAccessStream)await dataPackageView.GetDataAsync("DeviceIndependentBitmapV5");
                var file = await BitmapInterop.SaveBitmapToFileAsync(data);
                AddFile(file, true);

                return;
            }

            if (dataPackageView.Contains(StandardDataFormats.Bitmap))
            {
                var data = await dataPackageView.GetBitmapAsync();
                var file = await BitmapInterop.SaveBitmapToFileAsync(data);
                AddFile(file, true);

                return;
            }

            if (dataPackageView.Contains(StandardDataFormats.StorageItems))
            {
                var items = await dataPackageView.GetStorageItemsAsync();
                foreach (var file in items.OfType<IStorageFile>())
                    AddFile(file, false);

                return;
            }
        }
        catch (Exception ex)
        {
            this.SetErrored(ex);
        }
    }

    private void AddFile(IStorageFile storageFile, bool isTemporary)
    {
        if (storageFile == null) return;

        if (AttachedUri != null)
            throw new InvalidOperationException("A link is attached to this post!");

        if (storageFile is IStorageFilePropertiesWithAvailability properties && !properties.IsAvailable)
            throw new InvalidOperationException(resources.GetString("E_FileUnavailable"));

        // TODO: may not always cover webp/avif. dig into this.
        // Windows doesn't always report a content type (e.g. camera HEIC copies), so fall back to the extension.
        var contentType = storageFile.ContentType ?? "";
        var extension = System.IO.Path.GetExtension(storageFile.Name ?? "").ToLowerInvariant();
        var type = contentType.StartsWith("image/") ? ComposeViewAttachmentType.Image :
                   contentType.StartsWith("video") ? ComposeViewAttachmentType.Video :
                   IMAGE_FILE_EXTENSIONS.Contains(extension) || extension is ".heic" or ".heif" ? ComposeViewAttachmentType.Image :
                   VIDEO_FILE_EXTENSIONS.Contains(extension) ? ComposeViewAttachmentType.Video :
                   throw new InvalidOperationException(resources.GetString("E_NonImageOrVideo"));

        if (type == ComposeViewAttachmentType.Image)
        {
            if (AttachedFiles.Any(t => t.AttachmentType == ComposeViewAttachmentType.Video))
                throw new InvalidOperationException(resources.GetString("E_UnableToAddImageToVideoPost"));

            // app.bsky.embed.images caps at four. posting more needs an app.bsky.embed.gallery
            // record, which FishyFlip can't serialise yet.
            if (AttachedFiles.Where(t => t.AttachmentType == ComposeViewAttachmentType.Image).Count() + 1 > PostEmbedImagesViewModel.GridImages)
                throw new InvalidOperationException(resources.GetString("E_TooManyPhotos"));
        }

        if (type == ComposeViewAttachmentType.Video)
        {
            if (AttachedFiles.Any(t => t.AttachmentType == ComposeViewAttachmentType.Image))
                throw new InvalidOperationException(resources.GetString("E_UnableToAddVideoToImagePost"));

            if (AttachedFiles.Where(t => t.AttachmentType == ComposeViewAttachmentType.Video).Count() + 1 > 1)
                throw new InvalidOperationException(resources.GetString("E_TooManyVideos"));

        }

        AttachedFiles.Add(ActivatorUtilities.CreateInstance<ComposeViewAttachmentViewModel>(ServiceContainer.Scoped, this, storageFile, type, isTemporary));
    }

    internal void UpdateLoading(bool value)
    {
        OnPropertyChanged(nameof(CanPost));
    }
}
