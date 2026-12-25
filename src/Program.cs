using System.Diagnostics;
using Microsoft.Win32;

namespace RonPresence;

internal static class Program
{
    public const string BackgroundArgument = "--background";

    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        var background = args.Contains(BackgroundArgument);
        using var mutex = new Mutex(true, @"Local\RonPresence", out var isFirst);
        if (!isFirst)
        {
            if (!background) MessageBox.Show("Déjà lancé : l'icône est dans la zone de notification, près de l'horloge.", TrayApp.Title);
            return;
        }
        // Signal de l'installateur (installer/setup.iss) : se fermer pour être mis à jour ou désinstallé.
        using var quit = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\RonPresence.Quit");
        Application.Run(new TrayApp(quit, announce: !background));
    }
}

/// <summary>Icône près de l'horloge : état en cours, démarrage automatique, réglages, sortie.</summary>
internal sealed class TrayApp : ApplicationContext
{
    public const string Title = "Ready Or Not Better Presence";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunValue = "RonPresence";

    private readonly PresenceWorker _worker = new(Config.Load());
    private readonly NotifyIcon _icon;
    private readonly System.Windows.Forms.Timer _refresh = new() { Interval = 1000 };

    public TrayApp(EventWaitHandle quit, bool announce)
    {
        var status = new ToolStripMenuItem { Enabled = false };
        var autoStart = new ToolStripMenuItem("Démarrer avec Windows", null, (_, _) => ToggleAutoStart());
        var menu = new ContextMenuStrip();
        menu.Items.AddRange([
            status,
            new ToolStripSeparator(),
            autoStart,
            new ToolStripMenuItem("Modifier la configuration", null, (_, _) => Open(Config.FilePath)),
            new ToolStripMenuItem("Voir le journal", null, (_, _) => Open(Log.FilePath)),
            new ToolStripSeparator(),
            new ToolStripMenuItem("Quitter", null, (_, _) => ExitThread()),
        ]);
        menu.Opening += (_, _) => autoStart.Checked = IsAutoStart();

        _icon = new NotifyIcon
        {
            Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!),
            ContextMenuStrip = menu,
            Visible = true,
        };
        _refresh.Tick += (_, _) =>
        {
            if (quit.WaitOne(0))
            {
                ExitThread();
                return;
            }
            status.Text = _worker.Status;
            var text = $"{Title}\n{_worker.Status}";
            _icon.Text = text.Length > 120 ? text[..119] + "…" : text;
        };
        _refresh.Start();
        _worker.Start();
        if (announce) _icon.ShowBalloonTip(5000, Title, "Actif. Lance le jeu, Discord se met à jour tout seul.", ToolTipIcon.None);
    }

    protected override void ExitThreadCore()
    {
        _refresh.Stop();
        _icon.Visible = false;
        _worker.Stop();
        _icon.Dispose();
        base.ExitThreadCore();
    }

    private static string AutoStartCommand => $"\"{Environment.ProcessPath}\" {Program.BackgroundArgument}";

    private static bool IsAutoStart()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(RunValue) as string == AutoStartCommand;
    }

    private static void ToggleAutoStart()
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (IsAutoStart()) key.DeleteValue(RunValue, throwOnMissingValue: false);
        else key.SetValue(RunValue, AutoStartCommand);
    }

    private static void Open(string path)
    {
        if (File.Exists(path)) Process.Start(new ProcessStartInfo("notepad.exe", $"\"{path}\""));
    }
}
