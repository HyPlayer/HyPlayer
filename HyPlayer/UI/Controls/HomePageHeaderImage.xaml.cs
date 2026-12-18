using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media.Animation;
using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.WinUI.Animations;

namespace HyPlayer.UI.Controls;
#nullable enable

public sealed partial class HomePageHeaderImage : UserControl
{
    private const string BingBaseUrl = "https://www.bing.com";
    private const string BingDailyImageEndpoint =
        BingBaseUrl + "/HPImageArchive.aspx?format=js&idx=0&n=1&mkt=zh-CN";
    private const string CachedImageUrlKey = "Home.BingDailyImage.Url";
    private const string CachedCopyrightKey = "Home.BingDailyImage.Copyright";
    private const string CachedCopyrightUrlKey = "Home.BingDailyImage.CopyrightUrl";
    private readonly HttpClient _httpClient = Ioc.Default.GetRequiredService<HttpClient>();
    private CancellationTokenSource? _imageLoadCancellation;
    private Uri? _copyrightUri;

    public HomePageHeaderImage()
    {
        this.InitializeComponent();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _imageLoadCancellation?.Cancel();
        _imageLoadCancellation?.Dispose();
        _imageLoadCancellation = new CancellationTokenSource();
        _ = LoadBingDailyImageAsync(_imageLoadCancellation.Token);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _imageLoadCancellation?.Cancel();
        _imageLoadCancellation?.Dispose();
        _imageLoadCancellation = null;
        ImageUri = null;
        CopyrightInfoButton.Visibility = Visibility.Collapsed;
    }

    private async Task LoadBingDailyImageAsync(CancellationToken cancellationToken)
    {
        if (GetCachedDailyImage() is { } cached)
            ShowDailyImage(cached);

        try
        {
            using var response = await _httpClient.GetAsync(BingDailyImageEndpoint, cancellationToken);
            response.EnsureSuccessStatusCode();
            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            if (cancellationToken.IsCancellationRequested || ParseBingDailyImage(json) is not { } dailyImage)
                return;

            ShowDailyImage(dailyImage);
            CacheDailyImage(dailyImage);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to refresh Bing daily image: {ex}");
        }
    }

    private void ShowDailyImage(BingDailyImage dailyImage)
    {
        if (ImageUri != dailyImage.ImageUri) ImageUri = dailyImage.ImageUri;
        ToolTipService.SetToolTip(CopyrightInfoButton, $"Bing 每日一图 · {dailyImage.Copyright}");
        _copyrightUri = dailyImage.CopyrightUri;
        CopyrightInfoButton.Visibility = Visibility.Visible;
    }

    private static BingDailyImage? ParseBingDailyImage(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("images", out var images) ||
            images.ValueKind != JsonValueKind.Array || images.GetArrayLength() == 0)
            return null;

        var image = images[0];
        if (!image.TryGetProperty("url", out var urlElement))
            return null;

        var imageUri = ResolveBingUri(urlElement.GetString());
        if (imageUri is null)
            return null;

        var copyright = image.TryGetProperty("copyright", out var copyrightElement)
            ? copyrightElement.GetString()
            : null;
        var copyrightUri = image.TryGetProperty("copyrightlink", out var copyrightLinkElement)
            ? ResolveBingUri(copyrightLinkElement.GetString())
            : null;

        return new BingDailyImage(imageUri,
            string.IsNullOrWhiteSpace(copyright) ? "图片版权信息由 Bing 提供" : copyright,
            copyrightUri);
    }

    private static Uri? ResolveBingUri(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        return Uri.TryCreate(new Uri(BingBaseUrl), value, out var uri) && uri.Scheme is "https" or "http"
            ? uri
            : null;
    }

    private static void CacheDailyImage(BingDailyImage dailyImage)
    {
        var values = ApplicationData.Current.LocalSettings.Values;
        values[CachedImageUrlKey] = dailyImage.ImageUri.AbsoluteUri;
        values[CachedCopyrightKey] = dailyImage.Copyright;
        values[CachedCopyrightUrlKey] = dailyImage.CopyrightUri?.AbsoluteUri ?? string.Empty;
    }

    private static BingDailyImage? GetCachedDailyImage()
    {
        var values = ApplicationData.Current.LocalSettings.Values;
        if (!values.TryGetValue(CachedImageUrlKey, out var url)) return null;
        var imageUri = ResolveBingUri(url as string);
        if (imageUri is null)
            return null;

        values.TryGetValue(CachedCopyrightKey, out var text);
        values.TryGetValue(CachedCopyrightUrlKey, out var link);
        var copyright = text as string;
        var copyrightUri = ResolveBingUri(link as string);
        return new BingDailyImage(imageUri,
            string.IsNullOrWhiteSpace(copyright) ? "图片版权信息由 Bing 提供" : copyright,
            copyrightUri);
    }

    private async void OnCopyrightClick(object sender, RoutedEventArgs e)
    {
        if (_copyrightUri is not null)
            await Launcher.LaunchUriAsync(_copyrightUri);
    }

    public static readonly DependencyProperty ImageUriProperty = DependencyProperty.Register(
        nameof(ImageUri), typeof(Uri), typeof(HomePageHeaderImage), new PropertyMetadata(null));

    public Uri? ImageUri
    {
        get => (Uri?)GetValue(ImageUriProperty);
        private set => SetValue(ImageUriProperty, value);
    }

    private void OnImageOpened(object sender, Microsoft.Toolkit.Uwp.UI.Controls.ImageExOpenedEventArgs args)
    {
        if (_imageLoadCancellation is null || !new Windows.UI.ViewManagement.UISettings().AnimationsEnabled) return;
        AnimationBuilder.Create()
            .Opacity(1, 0, duration: TimeSpan.FromMilliseconds(300), easingMode: EasingMode.EaseOut)
            .Start(HeroImage);
    }

    private sealed record BingDailyImage(Uri ImageUri, string Copyright, Uri? CopyrightUri);
}
