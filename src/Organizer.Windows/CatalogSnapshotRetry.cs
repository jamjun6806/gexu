using System.Runtime.InteropServices;

namespace Organizer.Windows;

public sealed class DesktopCatalogChangedException(Exception inner)
    : IOException("桌面列表正在变化，暂时保留上一次完整结果。", inner);

internal static class CatalogSnapshotRetry
{
    internal static async Task<T> ReadAsync<T>(Func<Task<T>> read, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { return await read().ConfigureAwait(false); }
            catch (COMException error) when (error.HResult == unchecked((int)0x8000000B))
            {
                if (attempt == 2) throw new DesktopCatalogChangedException(error);
                await Task.Delay(40, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
