using System.Windows;

namespace DynamicIsland;

public partial class App : Application
{
    private Mutex? _single;
    private System.Windows.Forms.NotifyIcon? _tray;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
#if DEBUG
        const string name = @"Local\DynamicIsland.Debug"; // can run beside the released app
#else
        const string name = @"Local\DynamicIsland.App";
#endif
        _single = new Mutex(true, name, out var first);
        if (!first) { Shutdown(); return; }

        var island = new IslandWindow(Settings.Load());
        island.Show();

        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("Open", null, (_, _) => island.Expand());
        menu.Items.Add("Settings…", null, (_, _) => island.OpenSettings());
        menu.Items.Add("-");
        menu.Items.Add("Exit", null, (_, _) => Shutdown());
        _tray = new System.Windows.Forms.NotifyIcon
        {
            Icon = TrayIcon(), Text = "Dynamic Island", ContextMenuStrip = menu, Visible = true,
        };
        _tray.MouseClick += (_, a) => { if (a.Button == System.Windows.Forms.MouseButtons.Left) island.Expand(); };
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        _single?.Dispose();
        base.OnExit(e);
    }

    /// <summary>A small pill on a dark tile, drawn in code so the project needs no image file.</summary>
    private static System.Drawing.Icon TrayIcon()
    {
        using var bmp = new System.Drawing.Bitmap(32, 32);
        using (var g = System.Drawing.Graphics.FromImage(bmp))
        using (var pen = new System.Drawing.Pen(System.Drawing.Color.White, 13)
               { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round })
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(System.Drawing.Color.FromArgb(20, 20, 22));
            g.DrawLine(pen, 10, 16, 22, 16);
        }
        return System.Drawing.Icon.FromHandle(bmp.GetHicon());
    }
}
