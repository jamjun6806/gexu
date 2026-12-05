using System.Runtime.InteropServices;
using Organizer.Windows;

internal static class CatalogRetryChecks
{
    internal static void Run(Action<bool, string> check)
    {
        var calls = 0;
        var result = CatalogSnapshotRetry.ReadAsync(() => ++calls < 3
            ? Task.FromException<int>(new COMException("changed", unchecked((int)0x8000000B)))
            : Task.FromResult(7), default).GetAwaiter().GetResult();
        check(result == 7 && calls == 3, "catalog retries two changed snapshots before accepting a complete result");
        calls = 0;
        var original = new COMException("changed", unchecked((int)0x8000000B));
        try { CatalogSnapshotRetry.ReadAsync<int>(() => { calls++; return Task.FromException<int>(original); }, default).GetAwaiter().GetResult(); throw new Exception("Expected bounded retry failure"); }
        catch (DesktopCatalogChangedException error) { check(calls == 3 && ReferenceEquals(error.InnerException, original), "catalog retry is bounded and preserves original diagnostic exception"); }
        calls = 0;
        var other = new COMException("other", unchecked((int)0x80004005));
        try { CatalogSnapshotRetry.ReadAsync<int>(() => { calls++; return Task.FromException<int>(other); }, default).GetAwaiter().GetResult(); throw new Exception("Expected original error"); }
        catch (COMException error) { check(calls == 1 && ReferenceEquals(error, other), "unrelated catalog errors are not hidden or retried"); }
        calls = 0;
        try { CatalogSnapshotRetry.ReadAsync(() => { calls++; return Task.FromResult(1); }, new CancellationToken(true)).GetAwaiter().GetResult(); throw new Exception("Expected cancellation"); }
        catch (OperationCanceledException) { check(calls == 0, "catalog cancellation prevents another enumeration"); }
    }
}
