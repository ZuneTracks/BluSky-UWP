using UniSky.ViewModels.Chats;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace UniSky.Controls.Chats;

public sealed class ChatMessageTemplateSelector : DataTemplateSelector
{
    public DataTemplate MineTemplate { get; set; }
    public DataTemplate TheirsTemplate { get; set; }

    protected override DataTemplate SelectTemplateCore(object item)
        => item is ChatMessageViewModel { IsMine: true } ? MineTemplate : TheirsTemplate;

    protected override DataTemplate SelectTemplateCore(object item, DependencyObject container)
        => SelectTemplateCore(item);
}