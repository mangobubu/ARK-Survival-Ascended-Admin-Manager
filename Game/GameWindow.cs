using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;

namespace ArkAdmin.Game;

internal sealed class GameWindow(Process process, nint handle) : IDisposable
{
    public nint Handle { get; } = handle;
    public bool IsAlive => !process.HasExited && Native.IsWindow(Handle) && Owner(Handle) == process.Id;
    public bool IsForeground => IsAlive && Native.GetForegroundWindow() == Handle;

    private static uint Owner(nint window)
    {
        Native.GetWindowThreadProcessId(window, out uint id);
        return id;
    }

    public static GameWindow Find()
    {
        var candidates = new List<GameWindow>();
        foreach (var candidate in Process.GetProcessesByName("ArkAscended"))
        {
            try
            {
                var hwnd = candidate.MainWindowHandle;
                if (hwnd != 0 && Native.IsWindowVisible(hwnd) && Owner(hwnd) == candidate.Id && !candidate.HasExited)
                {
                    candidates.Add(new(candidate, hwnd));
                    continue;
                }
            }
            catch (InvalidOperationException) { /* The client closed during discovery. */ }
            catch (Win32Exception) { /* This process has no accessible interactive window. */ }
            candidate.Dispose();
        }
        if (candidates.Count == 1) return candidates[0];
        foreach (var target in candidates) target.Dispose();
        throw new InvalidOperationException(candidates.Count == 0
            ? "未找到可用的 ArkAscended.exe 窗口。请启动 ARK、进入游戏世界后重新连接。"
            : "检测到多个 ARK 客户端窗口。请保留要操作的一个，再连接。");
    }

    public async Task ActivateAsync(CancellationToken token)
    {
        if (!IsAlive) throw new InvalidOperationException("游戏窗口已关闭。请进入游戏后重新连接。");
        if (Native.IsIconic(Handle)) Native.ShowWindowAsync(Handle, 9);
        Native.SetForegroundWindow(Handle);
        for (var i = 0; i < 12; i++)
        {
            await Task.Delay(65, token);
            if (IsForeground && !Native.IsIconic(Handle)) return;
        }
        throw new InvalidOperationException("未能切换至游戏窗口。请先恢复游戏窗口，再从工具重试。");
    }

    public void CheckFocus(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!IsForeground) throw new InvalidOperationException("游戏已关闭或失去焦点，本次输入已停止。");
    }

    public Rectangle ClientBounds()
    {
        var origin = new Point();
        if (!Native.GetClientRect(Handle, out var rect) || !Native.ClientToScreen(Handle, ref origin))
            throw new InvalidOperationException("无法取得游戏窗口范围。");
        return new(origin.X, origin.Y, rect.Right, rect.Bottom);
    }

    public void Dispose() => process.Dispose();
}

internal static class Native
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32")] internal static extern bool IsWindow(nint window);
    [DllImport("user32")] internal static extern bool IsWindowVisible(nint window);
    [DllImport("user32")] internal static extern bool IsIconic(nint window);
    [DllImport("user32")] internal static extern bool SetForegroundWindow(nint window);
    [DllImport("user32")] internal static extern nint GetForegroundWindow();
    [DllImport("user32")] internal static extern bool ShowWindowAsync(nint window, int command);
    [DllImport("user32")] internal static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("user32")] internal static extern bool GetClientRect(nint window, out Rect rect);
    [DllImport("user32")] internal static extern bool ClientToScreen(nint window, ref Point point);
    [DllImport("user32")] internal static extern uint GetDpiForWindow(nint window);
}
