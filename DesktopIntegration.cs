using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace YiboEcho;

internal sealed record DesktopPreferences(bool MinimizeToTray = false, bool CloseToTray = false, bool StartInTray = false);

internal static class WindowsStartup
{
    private const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string EntryName = "YiboEcho";

    internal static string CommandFor(string executable) => $"\"{executable}\" --startup";

    internal static string? Read()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunPath);
        return key?.GetValue(EntryName) as string;
    }

    internal static void Write(string? command)
    {
        if (command is { Length: > 260 })
            throw new InvalidOperationException("程序路径过长，Windows 无法登记此启动项。");

        if (command is null)
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunPath, writable: true);
            key?.DeleteValue(EntryName, throwOnMissingValue: false);
            return;
        }

        using var writable = Registry.CurrentUser.CreateSubKey(RunPath);
        writable.SetValue(EntryName, command, RegistryValueKind.String);
    }
}

internal sealed partial class ChatWindow
{
    private NotifyIcon? tray;
    private ContextMenuStrip? trayMenu;
    private Icon? desktopIcon;
    private bool exiting;
    private FormWindowState lastVisibleState = FormWindowState.Normal;

    internal void InstallTray(bool fromStartup)
    {
        desktopIcon = CreateDesktopIcon();
        Icon = desktopIcon;
        trayMenu = CreateWorkspaceMenu();
        trayMenu.Items.Add(MenuCommand("打开回响", "\uE8A7", (_, _) => BeginInvoke(RestoreFromTray)));
        trayMenu.Items.Add(MenuCommand("设置", "\uE713", (_, _) => BeginInvoke(() =>
        {
            RestoreFromTray();
            ShowSettings();
        })));
        trayMenu.Items.Add(new ToolStripSeparator());
        trayMenu.Items.Add(MenuCommand("退出回响", "\uE8BB", (_, _) => BeginInvoke(() =>
        {
            exiting = true;
            Close();
        })));
        tray = new NotifyIcon { Icon = desktopIcon, Text = "回响 · YiboEcho", ContextMenuStrip = trayMenu, Visible = true };
        tray.MouseDoubleClick += (_, args) => { if (args.Button == MouseButtons.Left) RestoreFromTray(); };
        if (fromStartup && settings.Desktop.StartInTray)
        {
            Opacity = 0;
            Shown += (_, _) =>
            {
                HideToTray();
                Opacity = 1;
            };
        }
    }

    internal void RestoreFromTray()
    {
        if (IsDisposed || Disposing || exiting)
            return;
        if (!Visible)
        {
            WindowState = lastVisibleState;
            Show();
        }
        else if (WindowState == FormWindowState.Minimized)
        {
            WindowState = lastVisibleState;
        }
        Activate();
    }

    private void HideToTray()
    {
        if (tray is null)
            return;
        Hide();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (WindowState is FormWindowState.Normal or FormWindowState.Maximized && Visible)
            lastVisibleState = WindowState;
        else if (WindowState == FormWindowState.Minimized && tray is not null && settings.Desktop.MinimizeToTray && !exiting)
            HideToTray();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (e.CloseReason == CloseReason.UserClosing && tray is not null && !exiting && settings.Desktop.CloseToTray)
        {
            e.Cancel = true;
            HideToTray();
        }
    }

    private void DisposeTray()
    {
        if (tray is not null)
        {
            tray.Visible = false;
            tray.ContextMenuStrip = null;
            tray.Dispose();
            tray = null;
        }
        trayMenu?.Dispose();
        desktopIcon?.Dispose();
    }

    private static Icon CreateDesktopIcon()
    {
        using var bitmap = new Bitmap(32, 32);
        using var graphics = Graphics.FromImage(bitmap);
        using var tile = new GraphicsPath();
        using var fill = new SolidBrush(Accent);
        using var waveform = new Pen(Color.White, 2.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        tile.AddArc(1, 1, 10, 10, 180, 90);
        tile.AddArc(21, 1, 10, 10, 270, 90);
        tile.AddArc(21, 21, 10, 10, 0, 90);
        tile.AddArc(1, 21, 10, 10, 90, 90);
        tile.CloseFigure();
        graphics.FillPath(fill, tile);
        graphics.DrawLine(waveform, 7.5f, 16, 7.5f, 19);
        graphics.DrawLine(waveform, 13, 11, 13, 22);
        graphics.DrawLine(waveform, 19, 8, 19, 24);
        graphics.DrawLine(waveform, 24.5f, 13, 24.5f, 19);
        var handle = bitmap.GetHicon();
        try
        {
            using var borrowed = Icon.FromHandle(handle);
            return (Icon)borrowed.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint handle);
}

