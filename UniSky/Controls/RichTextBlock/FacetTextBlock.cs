using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Toolkit.Uwp.UI.Extensions;
using UniSky.Navigation;
using UniSky.Pages;
using UniSky.Services;
using UniSky.Services.Navigation;
using UniSky.ViewModels.Text;
using Windows.Foundation;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Documents;

namespace UniSky.Controls;

[TemplatePart(Name = "PART_TextBlock", Type = typeof(TextBlock))]
public sealed class FacetTextBlock : Control
{
    private static readonly DependencyProperty HyperlinkRouteProperty =
        DependencyProperty.RegisterAttached("HyperlinkRoute", typeof(NavigationRoute), typeof(FacetTextBlock), new PropertyMetadata(null));

    private static readonly DependencyProperty HyperlinkTagProperty =
        DependencyProperty.RegisterAttached("HyperlinkTag", typeof(string), typeof(FacetTextBlock), new PropertyMetadata(null));

    /// <summary>
    /// Handle of the text's author, used to offer "posts by user" for hashtags.
    /// </summary>
    public string AuthorHandle
    {
        get => (string)GetValue(AuthorHandleProperty);
        set => SetValue(AuthorHandleProperty, value);
    }

    public static readonly DependencyProperty AuthorHandleProperty =
        DependencyProperty.Register("AuthorHandle", typeof(string), typeof(FacetTextBlock), new PropertyMetadata(null));

    /// <summary>
    /// Overrides the colour of links, e.g. so they stay readable on an accent-coloured chat bubble.
    /// </summary>
    public Windows.UI.Xaml.Media.Brush HyperlinkForeground
    {
        get => (Windows.UI.Xaml.Media.Brush)GetValue(HyperlinkForegroundProperty);
        set => SetValue(HyperlinkForegroundProperty, value);
    }

    public static readonly DependencyProperty HyperlinkForegroundProperty =
        DependencyProperty.Register("HyperlinkForeground", typeof(Windows.UI.Xaml.Media.Brush), typeof(FacetTextBlock), new PropertyMetadata(null, OnInlinesChanged));

    public TextWrapping TextWrapping
    {
        get => (TextWrapping)GetValue(TextWrappingProperty);
        set => SetValue(TextWrappingProperty, value);
    }

    public static readonly DependencyProperty TextWrappingProperty =
        DependencyProperty.Register("TextWrapping", typeof(TextWrapping), typeof(FacetTextBlock), new PropertyMetadata(TextWrapping.Wrap));

    public bool IsTextSelectionEnabled
    {
        get => (bool)GetValue(IsTextSelectionEnabledProperty);
        set => SetValue(IsTextSelectionEnabledProperty, value);
    }

    public static readonly DependencyProperty IsTextSelectionEnabledProperty =
        DependencyProperty.Register("IsTextSelectionEnabled", typeof(bool), typeof(FacetTextBlock), new PropertyMetadata(false));

    public IList<FacetInline> Inlines
    {
        get => (IList<FacetInline>)GetValue(InlinesProperty);
        set => SetValue(InlinesProperty, value);
    }

    public static readonly DependencyProperty InlinesProperty =
        DependencyProperty.Register("Inlines", typeof(IList<FacetInline>), typeof(FacetTextBlock), new PropertyMetadata(null, OnInlinesChanged));

    private static void OnInlinesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FacetTextBlock text)
            return;

        text.UpdateInlines();
    }

    public FacetTextBlock()
    {
        this.DefaultStyleKey = typeof(FacetTextBlock);
    }

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();

        UpdateInlines();
    }

    private void UpdateInlines()
    {
        this.ApplyTemplate();

        if (this.FindDescendantByName("PART_TextBlock") is not TextBlock text)
            return;

        text.Inlines.Clear();

        // TODO: this could be cleaner
        foreach (var inline in Inlines ?? [])
        {
            var mention = inline.Properties.OfType<MentionProperty>()
                                           .FirstOrDefault();
            if (mention != null)
            {
                var hyperlink = new Hyperlink()
                {
                    Inlines = { new Run() { Text = inline.Text } }
                };

                hyperlink.Click += Hyperlink_Click;
                hyperlink.SetValue(HyperlinkRouteProperty, NavigationRoute.Profile(mention.Did.ToString()));

                text.Inlines.Add(hyperlink);
                continue;
            }

            var tag = inline.Properties.OfType<TagProperty>()
                                       .FirstOrDefault();
            if (tag != null)
            {
                var hyperlink = new Hyperlink()
                {
                    Inlines = { new Run() { Text = inline.Text } }
                };

                hyperlink.Click += TagHyperlink_Click;
                hyperlink.SetValue(HyperlinkTagProperty, tag.Tag);

                text.Inlines.Add(hyperlink);
                continue;
            }

            var link = inline.Properties.OfType<LinkProperty>()
                                        .FirstOrDefault();
            if (link != null && Uri.TryCreate(link.Url, UriKind.Absolute, out var uri))
            {
                var hyperlink = new Hyperlink()
                {
                    Inlines = { new Run() { Text = inline.Text } }
                };

                // A bsky.app or at:// link points at something we can show ourselves; anything else
                // goes to the shell as before.
                if (NavigationRoute.TryParse(uri, out var linkRoute))
                {
                    hyperlink.Click += Hyperlink_Click;
                    hyperlink.SetValue(HyperlinkRouteProperty, linkRoute);
                }
                else
                {
                    hyperlink.NavigateUri = uri;
                }

                text.Inlines.Add(hyperlink);
                continue;
            }

            text.Inlines.Add(new Run() { Text = inline.Text });
        }

        if (HyperlinkForeground is { } linkBrush)
        {
            foreach (var hyperlink in text.Inlines.OfType<Hyperlink>())
                hyperlink.Foreground = linkBrush;
        }
    }

    private void Hyperlink_Click(Hyperlink sender, HyperlinkClickEventArgs args)
    {
        if (sender.GetValue(HyperlinkRouteProperty) is not NavigationRoute route)
            return;

        NavigationScopeHost.FindFor(this)?.Navigate(new NavigationRequest(route));
    }

    // Like bsky.app, a hashtag offers a choice of searches rather than navigating straight away.
    private void TagHyperlink_Click(Hyperlink sender, HyperlinkClickEventArgs args)
    {
        if (sender.GetValue(HyperlinkTagProperty) is not string tag ||
            this.FindDescendantByName("PART_TextBlock") is not TextBlock text)
            return;

        var hashtag = "#" + tag;
        var flyout = new MenuFlyout();

        var all = new MenuFlyoutItem() { Text = $"See {hashtag} posts" };
        all.Click += (_, _) => Search(hashtag);
        flyout.Items.Add(all);

        var handle = AuthorHandle?.Trim().TrimStart('@');
        if (!string.IsNullOrEmpty(handle) && handle.Contains(".") && !handle.Contains(" "))
        {
            var byUser = new MenuFlyoutItem() { Text = $"See {hashtag} posts by user" };
            byUser.Click += (_, _) => Search($"{hashtag} from:{handle}");
            flyout.Items.Add(byUser);
        }

        flyout.Items.Add(new MenuFlyoutSeparator());
        var mute = new MenuFlyoutItem()
        {
            Text = $"Mute {hashtag}",
            Icon = new FontIcon() { Glyph = "\uE74F" }
        };
        mute.Click += async (_, _) => await UniSky.Controls.Moderation.MuteWordsDialog.ShowAsync(tag, tagsOnly: true);
        flyout.Items.Add(mute);

        var position = new Point(0, 0);
        try
        {
            var rect = sender.ContentStart.GetCharacterRect(LogicalDirection.Forward);
            position = new Point(rect.X, rect.Bottom);
        }
        catch { }

        flyout.ShowAt(text, position);
    }

    private void Search(string query)
    {
        NavigationScopeHost.FindFor(this)?.Navigate(new NavigationRequest(NavigationRoute.Search(query)));
    }
}