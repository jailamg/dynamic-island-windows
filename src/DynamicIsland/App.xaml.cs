using System.IO;
using System.Windows;

namespace DynamicIsland;

public partial class App : Application
{
    private Mutex? _single;
    private System.Windows.Forms.NotifyIcon? _tray;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (await Updater.TakePlaceAsync(e.Args)) { Shutdown(); return; } // this copy only came to replace the old one
#if DEBUG
        const string name = @"Local\DynamicIsland.Debug"; // can run beside the released app
#else
        const string name = @"Local\DynamicIsland.App";
#endif
        _single = new Mutex(true, name, out var first);
        if (!first) { Shutdown(); return; }

        var settings = Settings.Load();
        var island = new IslandWindow(settings);
        island.Show();

        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("Open", null, (_, _) => island.Expand());
        menu.Items.Add("Settings…", null, (_, _) => island.OpenSettings());
        var update = menu.Items.Add("Check for updates…", null, (_, _) =>
        {
            island.OpenSettings(SettingsPage.General);
            if (Updater.Found is null) _ = Updater.CheckAsync(quiet: false);
        });
        menu.Opening += (_, _) => update.Text = Updater.Found is { } found ? $"Update to {found.Version}…" : "Check for updates…";
        menu.Items.Add("-");
        menu.Items.Add("Exit", null, (_, _) => Shutdown());
        _tray = new System.Windows.Forms.NotifyIcon
        {
            Icon = TrayIcon(), Text = "Dynamic Island", ContextMenuStrip = menu, Visible = true,
        };
        _tray.MouseClick += (_, a) => { if (a.Button == System.Windows.Forms.MouseButtons.Left) island.Expand(); };
        _tray.BalloonTipClicked += (_, _) => island.OpenSettings(SettingsPage.General);

        if (e.Args.Contains(Updater.Done)) _tray.ShowBalloonTip(5000, "Dynamic Island", $"Updated to version {Updater.Current}.", System.Windows.Forms.ToolTipIcon.None);
        if (e.Args.Contains(Updater.NotDone)) _tray.ShowBalloonTip(5000, "Dynamic Island was not updated", "The new version could not be put in place, so this is still the old one. Click here to try again.", System.Windows.Forms.ToolTipIcon.Warning);
#if DEBUG
        if (Environment.GetEnvironmentVariable("ISLAND_PAGE") is not null) island.OpenSettings(SettingsPage.General); // for the checks
#endif
        _ = Updater.CleanUpAsync();
        _ = LookForUpdatesAsync(settings);
    }

    /// <summary>Once a day, a little after the start. A new version is told once; after that it is in the tray menu and in Settings.</summary>
    private async Task LookForUpdatesAsync(Settings settings)
    {
        var last = DateTime.MinValue;
        for (var wait = TimeSpan.FromSeconds(30); ; wait = TimeSpan.FromMinutes(10))
        {
            await Task.Delay(wait);
            if (!settings.CheckForUpdates || DateTime.UtcNow - last < TimeSpan.FromDays(1)) continue;
            last = DateTime.UtcNow;
            await Updater.CheckAsync(quiet: true);
            if (Updater.Found is not { } found || settings.ToldOfVersion == found.Version.ToString()) continue;
            settings.ToldOfVersion = found.Version.ToString();
            try { settings.Save(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // told again next time
            _tray!.ShowBalloonTip(5000, $"Dynamic Island {found.Version} is ready", "Click here to see what is new.", System.Windows.Forms.ToolTipIcon.None);
        }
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
