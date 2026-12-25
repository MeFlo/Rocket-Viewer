using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;

namespace RocketViewer;

public partial class MainWindow
{
    private const string PlacementVariable = "RV_UPDATE_WINDOW";
    private const int Normal = 1, Minimized = 2, Maximized = 3, RestoreToMaximized = 2;
    private UpdateWindow? _pendingWindow;

    // Keep WINDOWPLACEMENT workspace coordinates intact, including negative
    // positions on monitors to the left of the primary screen.
    [StructLayout(LayoutKind.Sequential)]
    private struct Placement
    {
        public int Length, Flags, ShowCommand;
        public int MinX, MinY, MaxX, MaxY;
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowPlacement(IntPtr handle, ref Placement placement);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPlacement(IntPtr handle, ref Placement placement);

    private sealed record UpdateWindow(int Left, int Top, int Right, int Bottom, int State, bool WasMaximized);

    private void PassWindowPlacement(ProcessStartInfo start)
    {
        var saved = _pendingWindow;
        var handle = new WindowInteropHelper(this).Handle;
        var placement = new Placement { Length = Marshal.SizeOf<Placement>() };
        if (handle != IntPtr.Zero && GetWindowPlacement(handle, ref placement)) {
            int state = WindowState switch {
                WindowState.Maximized => Maximized,
                WindowState.Minimized => Minimized,
                _ => Normal
            };
            saved = new(placement.Left, placement.Top, placement.Right, placement.Bottom,
                state, (placement.Flags & RestoreToMaximized) != 0);
        }
        if (saved != null) start.Environment[PlacementVariable] = JsonSerializer.Serialize(saved);
    }

    private void ReadUpdatePlacement(bool background)
    {
        var json = Environment.GetEnvironmentVariable(PlacementVariable);
        if (json == null) return;
        Environment.SetEnvironmentVariable(PlacementVariable, null);
        try {
            var saved = JsonSerializer.Deserialize<UpdateWindow>(json);
            if (saved == null || saved.Right <= saved.Left || saved.Bottom <= saved.Top ||
                saved.State is not (Normal or Minimized or Maximized)) return;
            _pendingWindow = background && saved.State == Minimized
                ? saved with { State = saved.WasMaximized ? Maximized : Normal } : saved;
            if (_pendingWindow.State == Minimized) ShowActivated = false;
        }
        catch (JsonException) { /* Fall back to the usual centered startup. */ }
    }

    private bool RestoreUpdatePlacement()
    {
        if (_pendingWindow is not { } saved) return false;
        _pendingWindow = null;
        var placement = new Placement {
            Length = Marshal.SizeOf<Placement>(),
            Left = saved.Left, Top = saved.Top, Right = saved.Right, Bottom = saved.Bottom,
            MaxX = -1, MaxY = -1, MinX = -1, MinY = -1,
            ShowCommand = saved.State,
            Flags = saved.State == Minimized && saved.WasMaximized ? RestoreToMaximized : 0
        };
        var handle = new WindowInteropHelper(this).Handle;
        // Move the normal window first so maximization uses the correct monitor.
        if (saved.State == Maximized) {
            var normal = placement;
            normal.ShowCommand = Normal;
            SetWindowPlacement(handle, ref normal);
        }
        bool restored = SetWindowPlacement(handle, ref placement);
        ShowActivated = true;
        return restored && saved.State == Minimized;
    }
}
