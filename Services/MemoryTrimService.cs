using System;
using System.Runtime;
using System.Threading.Tasks;
using System.Windows.Threading;
using ClipSidePanel.Interop;

namespace ClipSidePanel.Services;

/// <summary>
/// Compacts managed heaps (Gen2 + LOH) and trims the Windows working set after idle transitions
/// (startup, panel hide, or background image capture). Runs one-shot on demand — zero polling timers.
/// </summary>
internal sealed class MemoryTrimService : IDisposable
{
    private readonly DispatcherTimer _debounceTimer;
    private readonly Action? _beforeTrimOnUiThread;
    private bool _disposed;

    public MemoryTrimService(Dispatcher dispatcher, Action? beforeTrimOnUiThread = null)
    {
        _beforeTrimOnUiThread = beforeTrimOnUiThread;
        _debounceTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher);
        _debounceTimer.Tick += OnDebounceTick;
    }

    public void ScheduleTrim(int delayMs = 1500)
    {
        if (_disposed)
        {
            return;
        }

        _debounceTimer.Stop();
        _debounceTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(100, delayMs));
        _debounceTimer.Start();
    }

    public void CancelScheduledTrim()
    {
        _debounceTimer.Stop();
    }

    private void OnDebounceTick(object? sender, EventArgs e)
    {
        _debounceTimer.Stop();
        if (_disposed)
        {
            return;
        }

        _beforeTrimOnUiThread?.Invoke();

        _ = Task.Run(static () =>
        {
            try
            {
                GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                GC.WaitForPendingFinalizers();
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);

                // Ask Windows to move cold pages out of the process working set into standby memory.
                NativeMethods.SetProcessWorkingSetSizeEx(
                    NativeMethods.GetCurrentProcess(),
                    new IntPtr(-1),
                    new IntPtr(-1),
                    0);
            }
            catch (Exception)
            {
                // Best-effort memory compaction.
            }
        });
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _debounceTimer.Stop();
        _debounceTimer.Tick -= OnDebounceTick;
    }
}
