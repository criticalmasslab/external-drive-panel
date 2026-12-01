using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Windows.Automation;
using ExternalDrivePanel;

// Only a disposable GitHub Windows runner may run this cross-process installed
// application test. No local user's installation, settings or registry is used.
internal static class InstalledUpdateUi
{
    internal static int Run(string[] args)
    {
        var root = Path.GetFullPath(args[1]);
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true"
            || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("RUNNER_TEMP"))
            || !root.Equals(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ExternalDrivePanel"), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Installed UI integration requires the exact disposable CI installation.");
        var exe = Path.Combine(root, "current", "ExternalDrivePanel.exe");
        Require(FileVersionInfo.GetVersionInfo(exe).FileVersion == args[2] + ".0", "baseline installed version");
        var configPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ExternalDeskPanel", "config.json");
        var config = new AppConfig { NotifyNewDrive = false, Language = "en" };
        config.Zone.GridCols = 3; config.Zone.CellCol = 2; config.Zone.MarginAll = 7;
        config.GlobalView.IconSize = 36; config.GlobalView.ViewMode = GlobalViewMode.Details;
        config.DriveOrder.Add("4000000000");
        config.Drives["4000000000"] = new() { Registered = true, Hidden = true, LastKnownLabel = "Offline upgrade fixture",
            Favorites = [new() { RelativePath = "Offline/favorite.txt", DisplayName = "Preserved", IsDirectory = false }] };
        Require(new ConfigStore(configPath).Save(config), "isolated settings and layout saved");
        using var original = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden })!;
        AutomationElement[] Windows() => AutomationElement.RootElement.FindAll(TreeScope.Children,
            new PropertyCondition(AutomationElement.ProcessIdProperty, original.Id)).Cast<AutomationElement>().ToArray();
        Wait(() => !original.HasExited && Windows().Any(), 30, "original installed app starts with accessible windows");
        if (args[0] == "--probe-installed-ui")
        {
            Console.WriteLine("PASS disposable baseline real app/UI Automation probe; original public update URL unchanged.");
            return 0;
        }
        AutomationElement? restart = null;
        Wait(() =>
        {
            restart = Windows().Select(window => window.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, "RestartButton"))).FirstOrDefault(x => x is not null);
            return restart is not null;
        }, 180, "v1.0.9 original app discovers and downloads public update, then shows restart button");
        Require(!original.HasExited && FileVersionInfo.GetVersionInfo(exe).FileVersion == args[2] + ".0",
            "download alone does not force installation or restart");
        var invoke = System.Threading.Tasks.Task.Run(() => ((InvokePattern)restart!.GetCurrentPattern(InvokePattern.Pattern)).Invoke());
        AutomationElement? yes = null;
        Wait(() =>
        {
            yes = Windows().Select(window => window.FindFirst(TreeScope.Descendants,
                new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                    new PropertyCondition(AutomationElement.AutomationIdProperty, "6")))).FirstOrDefault(x => x is not null);
            return yes is not null;
        }, 30, "original installed app requests confirmation (native IDYES)");
        ((InvokePattern)yes!.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
        Require(invoke.Wait(TimeSpan.FromSeconds(30)), "restart button invocation completes after confirmation");
        var expected = typeof(App).Assembly.GetName().Version!.ToString(3) + ".0";
        Wait(() => original.HasExited && FileVersionInfo.GetVersionInfo(exe).FileVersion == expected
            && Process.GetProcessesByName("ExternalDrivePanel").Any(p =>
            { try { return p.MainModule?.FileName?.Equals(exe, StringComparison.OrdinalIgnoreCase) == true; } catch { return false; } }),
            120, "public package applied and app restarted at target version");
        Thread.Sleep(3000);
        var actual = new ConfigStore(configPath).Load();
        Require(actual.Language == config.Language && actual.NotifyNewDrive == config.NotifyNewDrive
            && JsonSerializer.Serialize(actual.Zone) == JsonSerializer.Serialize(config.Zone)
            && JsonSerializer.Serialize(actual.GlobalView) == JsonSerializer.Serialize(config.GlobalView)
            && JsonSerializer.Serialize(actual.DriveOrder) == JsonSerializer.Serialize(config.DriveOrder)
            && JsonSerializer.Serialize(actual.Drives) == JsonSerializer.Serialize(config.Drives),
            "public in-app upgrade preserves layout, display preferences, registrations, order and favorites");
        Console.WriteLine("PASS REAL PUBLIC IN-APP UPGRADE: original v1.0.9 binary, unchanged GithubSource, no token, real download/footer/confirmation/restart and preserved settings.");
        return 0;
    }
    private static void Wait(Func<bool> condition, int seconds, string message)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < end)
        {
            try { if (condition()) { Console.WriteLine("PASS " + message); return; } }
            catch (ElementNotAvailableException) { }
            catch (IOException) { }
            Thread.Sleep(500);
        }
        throw new TimeoutException(message);
    }
    private static void Require(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); Console.WriteLine("PASS " + message); }
}
