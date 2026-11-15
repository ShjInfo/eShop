using System.Globalization;

namespace eShop.ClientApp.Converters;

public sealed class ProductPictureSourceConverter : IValueConverter
{
#if DEBUG && WINDOWS
    private static readonly HttpClient LocalPictures = new(new HttpClientHandler { UseProxy = false });
#endif

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not string picture || string.IsNullOrWhiteSpace(picture))
            return ImageSource.FromFile("logo_header.png");

        if (!Uri.TryCreate(picture, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            return ImageSource.FromFile(picture);

#if DEBUG && WINDOWS
        if (uri.IsLoopback)
            return ImageSource.FromStream(token => ReadLocalPictureAsync(uri, token));
#endif
        return ImageSource.FromUri(uri);
    }

#if DEBUG && WINDOWS
    private static async Task<Stream> ReadLocalPictureAsync(Uri uri, CancellationToken token)
    {
        // WinUI image decoding needs a seekable stream, unlike the HTTP response stream.
        var bytes = await LocalPictures.GetByteArrayAsync(uri, token).ConfigureAwait(false);
        return new MemoryStream(bytes, writable: false);
    }
#endif

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
