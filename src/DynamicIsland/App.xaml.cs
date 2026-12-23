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

    private static System.Drawing.Icon TrayIcon()
    {
        using var file = GetResourceStream(new Uri("pack://application:,,,/DynamicIsland;component/app.ico")).Stream;
        return new System.Drawing.Icon(file, System.Windows.Forms.SystemInformation.SmallIconSize);
    }
}
