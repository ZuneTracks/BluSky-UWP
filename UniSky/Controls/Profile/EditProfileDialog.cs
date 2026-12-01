using System;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;
using FishyFlip;
using FishyFlip.Lexicon;
using FishyFlip.Lexicon.App.Bsky.Actor;
using FishyFlip.Lexicon.Com.Atproto.Repo;
using FishyFlip.Models;
using FishyFlip.Tools;
using BskyProfile = FishyFlip.Lexicon.App.Bsky.Actor.Profile;
using Microsoft.Extensions.DependencyInjection;
using UniSky.Services;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Shapes;

namespace UniSky.Controls.ProfileEditing;

/// <summary>
/// Edits the signed-in user's app.bsky.actor.profile record.
/// </summary>
internal static class EditProfileDialog
{
    private const string ProfileCollection = "app.bsky.actor.profile";
    private const int MaxBlobSize = 950_000;

    /// <summary>
    /// Returns true if the profile was saved.
    /// </summary>
    public static async Task<bool> ShowAsync()
    {
        var protocol = ServiceContainer.Scoped.GetRequiredService<IProtocolService>().Protocol;
        var did = protocol.Session?.Did;
        if (did == null)
            return false;

        var bannerImage = new ImageBrush { Stretch = Stretch.UniformToFill };
        var banner = new Border
        {
            Height = 90,
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x33, 0x80, 0x80, 0x80))
        };
        var bannerFill = new Border { Background = bannerImage };
        var bannerGrid = new Grid();
        bannerGrid.Children.Add(banner);
        bannerGrid.Children.Add(bannerFill);

        var avatarImage = new ImageBrush { Stretch = Stretch.UniformToFill };
        var avatar = new Ellipse
        {
            Width = 72,
            Height = 72,
            Fill = avatarImage,
            Stroke = new SolidColorBrush(Windows.UI.Color.FromArgb(0x55, 0x80, 0x80, 0x80)),
            StrokeThickness = 1,
            VerticalAlignment = VerticalAlignment.Center
        };

        var changeAvatar = new Button { Content = "Change avatar", Margin = new Thickness(12, 0, 0, 0) };
        var changeBanner = new Button { Content = "Change banner", Margin = new Thickness(8, 0, 0, 0) };
        var imageButtons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        imageButtons.Children.Add(changeAvatar);
        imageButtons.Children.Add(changeBanner);

        var imageRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        imageRow.Children.Add(avatar);
        imageRow.Children.Add(imageButtons);

        var displayName = new TextBox { Header = "Display name", MaxLength = 64, Margin = new Thickness(0, 12, 0, 0) };
        var description = new TextBox
        {
            Header = "Description",
            MaxLength = 256,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 96,
            Margin = new Thickness(0, 12, 0, 0)
        };
        var pronouns = new TextBox { Header = "Pronouns", MaxLength = 20, Margin = new Thickness(0, 12, 0, 0) };
        var website = new TextBox
        {
            Header = "Website",
            PlaceholderText = "https://example.com",
            InputScope = new InputScope { Names = { new InputScopeName(InputScopeNameValue.Url) } },
            Margin = new Thickness(0, 12, 0, 0)
        };

        var status = new TextBlock
        {
            Text = "Loading...",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.7,
            Margin = new Thickness(0, 12, 0, 0)
        };

        var panel = new StackPanel();
        panel.Children.Add(bannerGrid);
        panel.Children.Add(imageRow);
        panel.Children.Add(displayName);
        panel.Children.Add(description);
        panel.Children.Add(pronouns);
        panel.Children.Add(website);
        panel.Children.Add(status);

        var dialog = new ContentDialog
        {
            Title = "Edit profile",
            Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            PrimaryButtonText = "Save",
            SecondaryButtonText = "Cancel",
            IsPrimaryButtonEnabled = false
        };

        BskyProfile existing = null;
        StorageFile newAvatar = null;
        StorageFile newBanner = null;

        void ShowStatus(string message)
        {
            status.Text = message ?? "";
            status.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
        }

        async Task<StorageFile> PickAsync(ImageBrush preview)
        {
            var picker = new FileOpenPicker
            {
                SuggestedStartLocation = PickerLocationId.PicturesLibrary,
                ViewMode = PickerViewMode.Thumbnail
            };
            foreach (var type in new[] { ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".heic", ".webp" })
                picker.FileTypeFilter.Add(type);

            var file = await picker.PickSingleFileAsync();
            if (file == null)
                return null;

            using var stream = await file.OpenReadAsync();
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(stream);
            preview.ImageSource = bitmap;
            return file;
        }

        changeAvatar.Click += async (_, _) =>
        {
            try { newAvatar = await PickAsync(avatarImage) ?? newAvatar; }
            catch (Exception ex) { ShowStatus("Couldn't open image: " + ex.Message); }
        };

        changeBanner.Click += async (_, _) =>
        {
            try { newBanner = await PickAsync(bannerImage) ?? newBanner; }
            catch (Exception ex) { ShowStatus("Couldn't open image: " + ex.Message); }
        };

        dialog.Opened += async (_, _) =>
        {
            try
            {
                var (output, error) = await protocol.GetRecordAsync(did, ProfileCollection, "self");
                if (error != null && error.Detail?.Error != "RecordNotFound" && error.StatusCode != 404)
                    throw new ATNetworkErrorException(error);

                existing = output?.Value as BskyProfile;
                displayName.Text = existing?.DisplayName ?? "";
                description.Text = existing?.Description ?? "";
                pronouns.Text = existing?.Pronouns ?? "";
                website.Text = existing?.Website ?? "";

                // Show the current images through the app view, which serves them from the CDN.
                var view = (await protocol.GetProfileAsync(did)).HandleResult();
                if (!string.IsNullOrEmpty(view?.Avatar) && newAvatar == null)
                    avatarImage.ImageSource = new BitmapImage(new Uri(view.Avatar));
                if (!string.IsNullOrEmpty(view?.Banner) && newBanner == null)
                    bannerImage.ImageSource = new BitmapImage(new Uri(view.Banner));

                ShowStatus(null);
                dialog.IsPrimaryButtonEnabled = true;
            }
            catch (Exception ex)
            {
                ShowStatus("Couldn't load your profile: " + ex.Message);
            }
        };

        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                var site = website.Text.Trim();
                if (site.Length > 0)
                {
                    if (!site.Contains("://"))
                        site = "https://" + site;

                    if (!Uri.TryCreate(site, UriKind.Absolute, out var siteUri) ||
                        (siteUri.Scheme != Uri.UriSchemeHttp && siteUri.Scheme != Uri.UriSchemeHttps))
                    {
                        args.Cancel = true;
                        ShowStatus("Enter a valid website address.");
                        return;
                    }
                }

                ShowStatus("Saving...");

                var avatarBlob = existing?.Avatar;
                if (newAvatar != null)
                    avatarBlob = await UploadImageAsync(protocol, newAvatar, 1000, 1000);

                var bannerBlob = existing?.Banner;
                if (newBanner != null)
                    bannerBlob = await UploadImageAsync(protocol, newBanner, 3000, 1000);

                var record = new BskyProfile(
                    Empty(displayName.Text),
                    Empty(description.Text),
                    Empty(pronouns.Text),
                    Empty(site),
                    avatarBlob,
                    bannerBlob,
                    existing?.Labels,
                    existing?.JoinedViaStarterPack,
                    existing?.PinnedPost,
                    existing?.CreatedAt ?? DateTime.UtcNow);

                (await protocol.PutRecordAsync(did, ProfileCollection, "self", record)).HandleResult();
            }
            catch (Exception ex)
            {
                args.Cancel = true;
                ShowStatus("Couldn't save: " + ex.Message);
            }
            finally
            {
                deferral.Complete();
            }
        };

        try
        {
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        catch
        {
            // Another dialog is already open; only one can be shown at a time.
            return false;
        }
    }

    private static string Empty(string value)
    {
        value = value?.Trim();
        return string.IsNullOrEmpty(value) ? null : value;
    }

    // Profile images are limited to 1 MB and must be JPEG or PNG, so re-encode as JPEG until it fits.
    private static async Task<Blob> UploadImageAsync(ATProtocol protocol, StorageFile file, int maxWidth, int maxHeight)
    {
        using var input = await file.OpenReadAsync();
        var decoder = await BitmapDecoder.CreateAsync(input);
        var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);

        double width = decoder.OrientedPixelWidth;
        double height = decoder.OrientedPixelHeight;
        // Bluesky crops to fill the avatar/banner frame, so only shrink until the image still covers it.
        var scale = Math.Min(1.0, Math.Max(maxWidth / width, maxHeight / height));

        var output = new InMemoryRandomAccessStream();
        var quality = 0.9f;
        do
        {
            output.Size = 0;
            var properties = new BitmapPropertySet
            {
                ["ImageQuality"] = new BitmapTypedValue(quality, Windows.Foundation.PropertyType.Single)
            };

            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output, properties);
            encoder.SetSoftwareBitmap(bitmap);
            encoder.BitmapTransform.ScaledWidth = (uint)Math.Max(1, Math.Round(width * scale));
            encoder.BitmapTransform.ScaledHeight = (uint)Math.Max(1, Math.Round(height * scale));
            encoder.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Fant;
            await encoder.FlushAsync();

            quality -= 0.15f;
            if (quality < 0.45f)
            {
                quality = 0.75f;
                scale *= 0.75;
            }
        }
        while (output.Size > MaxBlobSize);

        output.Seek(0);
        using var content = new StreamContent(output.AsStreamForRead());
        content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");

        return (await protocol.UploadBlobAsync(content)).HandleResult().Blob;
    }
}
