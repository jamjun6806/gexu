using System.Runtime.CompilerServices;
using System.Windows.Media.Imaging;

namespace Organizer.App;

/// <summary>Shares frozen images for the exact bytes retained by IconProvider.
/// Weak keys follow that provider's eviction/clear lifetime without a second strong cache.</summary>
internal static class DecodedIconCache
{
    private static readonly ConditionalWeakTable<byte[], Lazy<Task<BitmapSource>>> Images = new();

    internal static Task<BitmapSource> GetAsync(byte[] bytes) => Images.GetValue(bytes,
        data => new(() => Task.Run<BitmapSource>(() =>
        {
            using var stream = new MemoryStream(data, writable: false);
            var bitmap = new BitmapImage();
            bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream; bitmap.EndInit(); bitmap.Freeze();
            return bitmap;
        }))).Value;
}
