using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using DeskManager.Helpers;
using DeskManager.Services;
using DeskManager.Windows;
using WinForms = System.Windows.Forms;

namespace DeskManager;

public partial class App : Application
{
    private Mutex? _instance;
    private EventWaitHandle? _settingsSignal;
    private EventWaitHandle? _quitSignal;
    private GridManager? _manager;
    private DesktopDrawService? _drawService;
    private WinForms.NotifyIcon? _tray;
    private SettingsWindow? _settings;
    private OverviewWindow? _overview;
    private UpdateWindow? _updateWindow;
    private List<ReleaseInfo> _updates = [];
    private DateTime _lastUpdateCheck;
    private bool _installing;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // "--data <folder>" runs a separate copy with its own settings and its own pretend desktop.
        int dataArg = Array.IndexOf(e.Args, "--data");
        string? testDir = dataArg >= 0 && dataArg + 1 < e.Args.Length ? Path.GetFullPath(e.Args[dataArg + 1]) : null;
        string dataDir = testDir ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DeskManager");
        string[] desktops = testDir != null
            ? [Directory.CreateDirectory(Path.Combine(testDir, "Desktop")).FullName]
            : [Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)];

        // Two copies would move the same files. A second start opens the settings of the first.
        string id = "DeskManager-" + (testDir == null ? "main" : testDir.Replace(Path.DirectorySeparatorChar, '_'));
        _settingsSignal = new EventWaitHandle(false, EventResetMode.AutoReset, id + "-settings");
        _quitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, id + "-quit");
        _instance = new Mutex(true, id, out bool first);
        bool quit = e.Args.Contains("--quit");
        if (!first)
        {
            (quit ? _quitSignal : _settingsSignal).Set();
            if (quit)
                try { _instance.WaitOne(20000); } catch (AbandonedMutexException) { } // the other copy has ended
            Shutdown();
            return;
        }
        ThreadPool.RegisterWaitForSingleObject(_settingsSignal, (_, _) => Dispatcher.BeginInvoke(OpenSettings), null, -1, false);
        ThreadPool.RegisterWaitForSingleObject(_quitSignal, (_, _) => Dispatcher.BeginInvoke(() => Shutdown()), null, -1, false);

        DispatcherUnhandledException += (_, error) =>
        {
            File.AppendAllText(Path.Combine(dataDir, "errors.log"), $"{DateTime.Now:s} {error.Exception}\n\n");
            error.Handled = _manager != null;
        };

        _manager = new GridManager(dataDir, desktops);
        if (quit)
        {
            _manager.Load(); // OnExit returns files a crash may have left in storage
            Shutdown();
            return;
        }
        BuildTray(_manager);
        _tray!.Visible = testDir == null; // a test copy next to the real one would only confuse
        _manager.Notified += text => { if (_manager.Config.NotificationsEnabled) ShowBalloon(text, isUpdate: false); };
        _manager.SettingsRequested += OpenSettings;
        _manager.SearchRequested += ToggleOverview;
        _manager.Start();

        _drawService = new DesktopDrawService();
        _drawService.GridDrawn += rect => _manager.CreateGrid(rect);
        _drawService.MouseDown += _manager.OnMouseDown;
        _drawService.MouseDown += point => { if (_overview?.Contains(point) == false) _overview.Close(); };
        _drawService.LeftDoubleClicked += _manager.ToggleAll;
        _drawService.RightDoubleClicked += _manager.ToggleDesktopIcons;

        SessionEnding += (_, _) => _manager.Close();
        if (testDir == null)
        {
            _ = ShowWhatsNew();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(5) };
            timer.Tick += (_, _) => _ = CheckForUpdates();
            timer.Start();
            _ = CheckForUpdates();
        }
        if (e.Args.Contains("--settings") || e.Args.Contains("--first-launch")) OpenSettings();
    }

    private void BuildTray(GridManager manager)
    {
        _tray = new WinForms.NotifyIcon
        {
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!),
            Text = "DeskManager",
            Visible = true
        };
        _tray.BalloonTipClicked += (_, _) => { if (_tray.Tag != null) OpenUpdate(); };
        _tray.MouseUp += (_, e) => { if (e.Button == WinForms.MouseButtons.Right) OpenTrayMenu(manager); };
        _tray.MouseDoubleClick += (_, e) => { if (e.Button == WinForms.MouseButtons.Left) manager.ToggleAll(); };
    }

    private void OpenTrayMenu(GridManager manager)
    {
        var menu = new ContextMenu();
        if (_updates.Count > 0)
        {
            menu.Add($"Update to {_updates[0].Version}", OpenUpdate, "\uE896");
            menu.Items.Add(new Separator());
        }
        menu.Add("New grid", () => manager.CreateGrid(), "\uE710");
        menu.Add("Overview", ToggleOverview, "\uE80A");
        menu.Add(manager.GridsVisible ? "Hide grids and icons" : "Show grids and icons", manager.ToggleAll, manager.GridsVisible ? "\uED1A" : "\uE7B3");

        var spaces = menu.Add("Spaces", glyph: "\uE737");
        foreach (var space in manager.Config.Spaces)
            spaces.Add(space.Name, () => manager.SwitchSpace(space.Id), isChecked: space == manager.ActiveSpace);

        menu.Add("Privacy mode", () => manager.SetPrivacy(!manager.Config.Privacy), "\uED1A", manager.Config.Privacy);
        menu.Add("Lock grids", () => { manager.Config.LockGrids = !manager.Config.LockGrids; manager.ApplyTheme(); }, "\uE72E", manager.Config.LockGrids);

        menu.Items.Add(new Separator());
        menu.Add("Settings", OpenSettings, "\uE713");
        menu.Add("Exit", Shutdown, "\uE7E8");
        menu.Open();
    }

    private void ToggleOverview()
    {
        if (_overview != null) { _overview.Close(); return; }
        _overview = new OverviewWindow(_manager!);
        _overview.Closed += (_, _) => _overview = null;
        _overview.Show();
    }

    // ─── Updates ────────────────────────────────────────────────────────────

    private void ShowBalloon(string text, bool isUpdate)
    {
        _tray!.Tag = isUpdate ? "update" : null;
        _tray.ShowBalloonTip(6000, "DeskManager", text, WinForms.ToolTipIcon.None);
    }

    private async Task CheckForUpdates()
    {
        var config = _manager!.Config;
        if (!config.CheckForUpdates) return;

        if (DateTime.Now - _lastUpdateCheck > TimeSpan.FromHours(6) && await UpdateService.GetReleasesAsync() is { } releases)
        {
            _lastUpdateCheck = DateTime.Now;
            var known = _updates.FirstOrDefault()?.Version;
            _updates = releases.Where(r => r.Version > UpdateService.Current).ToList();
            if (_updates.Count > 0 && _updates[0].Version != known && _updates[0].Version.ToString() != config.SkippedVersion && !config.InstallUpdates)
                ShowBalloon($"Version {_updates[0].Version} is available. Click to see what's new.", isUpdate: true);
        }

        // Only while nobody is using the PC, because the grids disappear for a moment.
        if (config.InstallUpdates && _updates.Count > 0 && !_installing && _updates[0].Version.ToString() != config.SkippedVersion && Win32Helper.IdleTime > TimeSpan.FromMinutes(5))
        {
            _installing = true;
            if (await UpdateService.InstallAsync(_updates[0], _ => { }) is { } error) _manager.Notify(error);
        }
    }

    private void OpenUpdate()
    {
        if (_updates.Count > 0) ShowUpdateWindow(_updates, installed: false);
    }

    private void ShowUpdateWindow(List<ReleaseInfo> releases, bool installed)
    {
        _updateWindow?.Close();
        _updateWindow = new UpdateWindow(_manager!, releases, installed);
        _updateWindow.Show();
        _updateWindow.Activate();
    }

    private async Task ShowWhatsNew()
    {
        var config = _manager!.Config;
        var last = config.LastVersion;
        config.LastVersion = UpdateService.Current.ToString();
        _manager.SaveSoon();
        if (!Version.TryParse(last, out var before) || before >= UpdateService.Current) return;

        var news = (await UpdateService.GetReleasesAsync())?.Where(r => r.Version > before && r.Version <= UpdateService.Current).ToList();
        if (news?.Count > 0) ShowUpdateWindow(news, installed: true);
    }

    private void OpenSettings()
    {
        if (_manager == null) return;
        if (_settings == null)
        {
            _settings = new SettingsWindow(_manager);
            _settings.Closed += (_, _) => _settings = null;
            _settings.Show();
        }
        _settings.Activate();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _drawService?.Dispose();
        _manager?.Close();
        _tray?.Dispose();
        base.OnExit(e);
    }
}
