using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Scrova.Controls;

/// <summary>Cover, title, artist, delivery status and age of one scrobble.</summary>
public sealed partial class ScrobbleRowView : UserControl
{
    public static readonly DependencyProperty RowProperty = DependencyProperty.Register(
        nameof(Row),
        typeof(ScrobbleRow),
        typeof(ScrobbleRowView),
        new PropertyMetadata(null, (d, e) => ((ScrobbleRowView)d).OnRowChanged(e.OldValue as ScrobbleRow)));

    private string? _shownArtworkPath;

    public ScrobbleRowView()
    {
        InitializeComponent();
    }

    /// <summary>Side of the cover in effective pixels.</summary>
    public double ThumbnailSize { get; set; } = 32;

    public ScrobbleRow? Row
    {
        get => (ScrobbleRow?)GetValue(RowProperty);
        set => SetValue(RowProperty, value);
    }

    private void OnRowChanged(ScrobbleRow? previous)
    {
        if (previous is not null)
        {
            previous.PropertyChanged -= OnRowPropertyChanged;
        }

        if (Row is { } row)
        {
            row.PropertyChanged += OnRowPropertyChanged;
        }

        Render();
    }

    private void OnRowPropertyChanged(object? sender, PropertyChangedEventArgs e) => Render();

    private void Render()
    {
        VisualStateManager.GoToState(this, Row?.IsFailed == true ? "Failed" : "Normal", useTransitions: false);
        ShowArtwork(Row?.ArtworkPath);
    }

    private void ShowArtwork(string? path)
    {
        if (path == _shownArtworkPath)
        {
            return;
        }

        _shownArtworkPath = path;
        ArtworkFallback.Visibility = Visibility.Visible;
        if (path is null)
        {
            ArtworkImage.Source = null;
            return;
        }

        // Loading by URI decodes off the UI thread, so scrolling through the history stays smooth.
        var bitmap = new BitmapImage
        {
            DecodePixelType = DecodePixelType.Logical,
            DecodePixelWidth = (int)ThumbnailSize,
        };
        bitmap.ImageOpened += (_, _) =>
        {
            if (path == _shownArtworkPath)
            {
                ArtworkFallback.Visibility = Visibility.Collapsed;
            }
        };
        bitmap.UriSource = new Uri(path);
        ArtworkImage.Source = bitmap;
    }
}
