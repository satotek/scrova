using Windows.Security.Cryptography;
using Windows.Storage.Streams;

namespace Scrova;

/// <summary>Hands encoded image bytes to the WinRT decoders, which only read from streams.</summary>
internal static class ImageStream
{
    public static async Task<InMemoryRandomAccessStream> OpenAsync(byte[] image)
    {
        var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(CryptographicBuffer.CreateFromByteArray(image));
        stream.Seek(0);
        return stream;
    }
}
