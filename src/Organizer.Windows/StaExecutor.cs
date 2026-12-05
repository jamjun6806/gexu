namespace Organizer.Windows;

public sealed class StaExecutor : IDisposable
{
    private readonly Thread _thread;
    private readonly System.Windows.Forms.Control _control;
    private readonly ManualResetEventSlim _ready = new();
    private bool _disposed;
    public StaExecutor()
    {
        System.Windows.Forms.Control? control = null;
        _thread = new Thread(() =>
        {
            control = new System.Windows.Forms.Control();
            _ = control.Handle;
            _ready.Set();
            System.Windows.Forms.Application.Run();
            control.Dispose();
        }) { IsBackground = true, Name = "Organizer Shell STA" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start(); _ready.Wait(); _control = control!;
    }
    public Task<T> RunAsync<T>(Func<T> action)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _control.BeginInvoke(() => { try { completion.SetResult(action()); } catch (Exception e) { completion.SetException(e); } });
        return completion.Task;
    }
    public Task RunAsync(Action action) => RunAsync(() => { action(); return true; });
    public void Dispose()
    {
        if (_disposed) return; _disposed = true;
        _control.BeginInvoke(System.Windows.Forms.Application.ExitThread);
        _thread.Join(3000); _ready.Dispose();
    }
}
