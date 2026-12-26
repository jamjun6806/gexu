using System.Runtime.CompilerServices;
using System.Windows.Media.Imaging;

namespace Organizer.App;

/// <summary>Shares frozen images between mounted views while allowing unused images to be collected.</summary>
internal static class DecodedIconCache
{
    private static readonly ConditionalWeakTable<byte[], Entry> Images = new();

    internal static Task<BitmapSource> GetAsync(byte[] bytes) => Images.GetValue(bytes, _ => new()).GetAsync(bytes);

    private sealed class Entry
    {
        private readonly object _gate = new();
        private WeakReference<BitmapSource>? _image;
        private Task<BitmapSource>? _pending;

        internal Task<BitmapSource> GetAsync(byte[] bytes)
        {
            lock (_gate)
            {
                if (_image is not null && _image.TryGetTarget(out var image)) return Task.FromResult(image);
                return _pending ??= Task.Run(() => Decode(bytes));
            }
        }

        private BitmapSource Decode(byte[] bytes)
        {
            try
            {
                using var stream = new MemoryStream(bytes, writable: false);
                var bitmap = new BitmapImage();
                bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.StreamSource = stream; bitmap.EndInit(); bitmap.Freeze();
                lock (_gate) _image = new(bitmap);
                return bitmap;
            }
            finally { lock (_gate) _pending = null; }
        }
    }
}
