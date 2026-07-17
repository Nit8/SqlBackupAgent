using System.Diagnostics;

namespace SqlBackupAgent.App;

/// <summary>
/// Handles install/uninstall of the SqlBackupAgent Windows Service via sc.exe.
/// Requires the executable to be run as Administrator.
/// </summary>
public static class ServiceInstallerHelper
{
    public const string ServiceName = "SqlBackupAgent";
    public const string DisplayName = "SQL Backup Agent";
    public const string Description = "Runs scheduled SQL Server and Firebase backups to local/network destinations.";

    public static void Handle(string command)
    {
        var exePath = Environment.ProcessPath
            ?? AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar) + ".exe";

        if (command == "install-service")
        {
            Install(exePath);
        }
        else if (command == "uninstall-service")
        {
            Uninstall();
        }
    }

    private static void Install(string exePath)
    {
        if (!OperatingSystem.IsWindows())
        {
            Console.Error.WriteLine("Windows Service install is only available on Windows.");
            return;
        }

        Console.WriteLine($"Installing service '{ServiceName}'...");
        Console.WriteLine($"  Binary: {exePath}");

        // Remove existing service (if any) silently
        RunSc("stop", ServiceName, ignoreErrors: true);
        RunSc("delete", ServiceName, ignoreErrors: true);

        // Create service with automatic start
        // sc.exe has quirky parsing: it expects `option= value` as TWO separate tokens
        // (e.g. `binPath= "C:\path with spaces\app.exe"` is two tokens: `binPath=` and the quoted path).
        // So we pre-quote values that contain spaces and DO NOT re-quote inside RunSc.
        RunSc("create", ServiceName, $"binPath= \"{exePath}\"", $"DisplayName= \"{DisplayName}\"", "start= auto");

        // Set description
        RunSc("description", ServiceName, $"\"{Description}\"");

        // Configure failure recovery: restart after 60s on crashes 1, 2, 3
        RunSc("failure", ServiceName, "reset= 86400", "actions= restart/60000/restart/60000/restart/60000");

        // Start it
        RunSc("start", ServiceName);

        Console.WriteLine($"Service '{ServiceName}' installed and started.");
        Console.WriteLine();
        Console.WriteLine("To manage the service:");
        Console.WriteLine($"  - Services MMC (services.msc) -> look for '{DisplayName}'");
        Console.WriteLine($"  - net stop {ServiceName}  /  net start {ServiceName}");
        Console.WriteLine($"  - sc.exe stop {ServiceName}  /  sc.exe start {ServiceName}");
    }

    private static void Uninstall()
    {
        if (!OperatingSystem.IsWindows())
        {
            Console.Error.WriteLine("Windows Service uninstall is only available on Windows.");
            return;
        }

        Console.WriteLine($"Uninstalling service '{ServiceName}'...");
        RunSc("stop", ServiceName, ignoreErrors: true);
        RunSc("delete", ServiceName);
        Console.WriteLine($"Service '{ServiceName}' removed.");
    }

    private static void RunSc(string verb, string serviceName, params string[] extraArgs)
    {
        RunSc(verb, serviceName, ignoreErrors: false, extraArgs);
    }

    private static void RunSc(string verb, string serviceName, bool ignoreErrors, params string[] extraArgs)
    {
        // sc.exe has quirky parsing: it expects `option= value` as TWO separate tokens
        // (e.g. `binPath= "C:\path with spaces\app.exe"` is two tokens: `binPath=` and the quoted path).
        // So we do NOT re-quote the args here. Callers must pre-quote values that contain spaces.
        var args = new List<string> { verb, serviceName };
        args.AddRange(extraArgs);
        var psi = new ProcessStartInfo
        {
            FileName = "sc.exe",
            Arguments = string.Join(" ", args),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        try
        {
            using var p = Process.Start(psi);
            if (p == null) throw new InvalidOperationException("Failed to start sc.exe");
            var stdout = p.StandardOutput.ReadToEnd();
            var stderr = p.StandardError.ReadToEnd();
            p.WaitForExit();
            var code = p.ExitCode;
            if (stdout.Length > 0) Console.WriteLine(stdout.Trim());
            if (stderr.Length > 0) Console.Error.WriteLine(stderr.Trim());
            if (code != 0 && !ignoreErrors)
                throw new InvalidOperationException($"sc.exe {verb} {serviceName} failed with exit code {code}");
        }
        catch (Exception) when (ignoreErrors)
        {
            // ignored
        }
    }
}
