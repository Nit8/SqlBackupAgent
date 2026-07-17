using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Quartz;
using Serilog;
using SqlBackupAgent.App;
using SqlBackupAgent.Core.BackupEngines;
using SqlBackupAgent.Core.Configuration;
using SqlBackupAgent.Core.Destinations;
using SqlBackupAgent.Core.Scheduler;

// ==========================================
//  SqlBackupAgent - entry point
// ==========================================
//  Modes:
//    (no args)              -> run as Windows Service (or interactive console)
//    run-job <name>         -> run one job synchronously and exit
//    run-all                -> run all enabled jobs synchronously and exit
//    list-jobs              -> print configured jobs and exit
//    validate-config        -> validate config and exit
//    install-service        -> register Windows Service (requires admin)
//    uninstall-service      -> unregister Windows Service (requires admin)
// ==========================================

var argsList = args.ToList();
var command = argsList.FirstOrDefault()?.ToLowerInvariant();
var commandArgs = argsList.Skip(1).ToList();

// Special-case service install/uninstall: these don't require the host to be built.
if (command == "install-service" || command == "uninstall-service")
{
    ServiceInstallerHelper.Handle(command);
    return 0;
}

// Bootstrap configuration early so we can resolve paths for ad-hoc commands.
var config = new ConfigurationBuilder()
    .SetBasePath(AppContext.BaseDirectory)
    .AddJsonFile("appsettings.json", optional: false)
    .AddJsonFile("appsettings.Development.json", optional: true)
    .AddEnvironmentVariables()
    .Build();

var jobsPath = config["Jobs:Path"] ?? "jobs.json";
var fullJobsPath = Path.IsPathRooted(jobsPath)
    ? jobsPath
    : Path.Combine(AppContext.BaseDirectory, jobsPath);

// Ad-hoc commands (no Windows Service host required)
switch (command)
{
    case "run-job":
        return await RunOneCommandAsync(fullJobsPath, commandArgs);
    case "run-all":
        return await RunAllCommandAsync(fullJobsPath);
    case "list-jobs":
        return ListJobsCommand(fullJobsPath);
    case "validate-config":
        return await ValidateConfigCommandAsync(fullJobsPath);
    case null:
    case "":
        // fall through to host startup (Windows Service mode)
        break;
    default:
        Console.Error.WriteLine($"Unknown command: {command}");
        Console.Error.WriteLine();
        PrintUsage();
        return 2;
}

// Otherwise: start as a hosted service (Windows Service when invoked by SCM,
// interactive console when launched manually).
var builder = Host.CreateApplicationBuilder(args);
builder.Configuration.AddJsonFile("appsettings.json", optional: false, reloadOnChange: true);

// Serilog
Log.Logger = new LoggerConfiguration()
    .ReadFrom.Configuration(builder.Configuration)
    .Enrich.FromLogContext()
    .CreateLogger();
builder.Logging.ClearProviders();
builder.Logging.AddSerilog(Log.Logger);

// Windows Service support
builder.Services.AddWindowsService(opts =>
{
    opts.ServiceName = "SqlBackupAgent";
});

// Quartz
builder.Services.AddQuartz(q =>
{
    q.UseSimpleTypeLoader();
    q.UseInMemoryStore();
    q.UseDefaultThreadPool(tp => tp.MaxConcurrency = 5);
});
builder.Services.AddQuartzHostedService(q => q.WaitForJobsToComplete = true);

// Core services
builder.Services.AddSingleton<ConfigLoader>();
builder.Services.AddSingleton<BackupJobRunner>();
builder.Services.AddSingleton<QuartzSchedulerInitializer>();
builder.Services.AddSingleton<IBackupEngine, SqlServerBackupEngine>();
builder.Services.AddSingleton<IBackupEngine, FirebaseBackupEngine>();
builder.Services.AddSingleton<IDestination, LocalNetworkDestination>();

builder.Services.AddSingleton<BackupHostedService>();

var host = builder.Build();
await host.RunAsync();
return 0;

// ===========================================
//  Ad-hoc command implementations
// ===========================================

static void PrintUsage()
{
    Console.WriteLine("SqlBackupAgent - SQL Server & Firebase backup utility");
    Console.WriteLine();
    Console.WriteLine("Usage:");
    Console.WriteLine("  SqlBackupAgent                       Run as Windows Service (or interactive)");
    Console.WriteLine("  SqlBackupAgent run-job <name>        Run a single job by name");
    Console.WriteLine("  SqlBackupAgent run-all               Run all enabled jobs once");
    Console.WriteLine("  SqlBackupAgent list-jobs             List configured jobs");
    Console.WriteLine("  SqlBackupAgent validate-config       Validate jobs.json syntax & connectivity");
    Console.WriteLine("  SqlBackupAgent install-service       Register as Windows Service (admin)");
    Console.WriteLine("  SqlBackupAgent uninstall-service     Remove Windows Service (admin)");
}

static IServiceCollection BuildAdHocServices(IConfiguration configuration)
{
    var services = new ServiceCollection();
    services.AddLogging(b =>
    {
        b.AddConfiguration(configuration.GetSection("Logging"));
        b.AddSimpleConsole(o =>
        {
            o.SingleLine = true;
            o.TimestampFormat = "yyyy-MM-dd HH:mm:ss ";
        });
    });
    services.AddSingleton<ConfigLoader>();
    services.AddSingleton<BackupJobRunner>();
    services.AddSingleton<IBackupEngine, SqlServerBackupEngine>();
    services.AddSingleton<IBackupEngine, FirebaseBackupEngine>();
    services.AddSingleton<IDestination, LocalNetworkDestination>();
    return services;
}

static async Task<int> RunOneCommandAsync(string jobsPath, List<string> commandArgs)
{
    if (commandArgs.Count == 0)
    {
        Console.Error.WriteLine("Usage: SqlBackupAgent run-job <name>");
        return 2;
    }
    var jobName = commandArgs[0];

    var configuration = new ConfigurationBuilder()
        .SetBasePath(AppContext.BaseDirectory)
        .AddJsonFile("appsettings.json", optional: false)
        .Build();
    var services = BuildAdHocServices(configuration);
    var sp = services.BuildServiceProvider();
    var runner = sp.GetRequiredService<BackupJobRunner>();

    try
    {
        var result = await runner.RunJobAsync(jobsPath, jobName);
        PrintResult(result);
        return result.Success ? 0 : 1;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"ERROR: {ex.Message}");
        return 1;
    }
}

static async Task<int> RunAllCommandAsync(string jobsPath)
{
    var configuration = new ConfigurationBuilder()
        .SetBasePath(AppContext.BaseDirectory)
        .AddJsonFile("appsettings.json", optional: false)
        .Build();
    var services = BuildAdHocServices(configuration);
    var sp = services.BuildServiceProvider();
    var runner = sp.GetRequiredService<BackupJobRunner>();

    var results = await runner.RunAllAsync(jobsPath);
    Console.WriteLine();
    Console.WriteLine("===== SUMMARY =====");
    foreach (var r in results) PrintResult(r);
    return results.All(r => r.Success) ? 0 : 1;
}

static int ListJobsCommand(string jobsPath)
{
    var configuration = new ConfigurationBuilder()
        .SetBasePath(AppContext.BaseDirectory)
        .AddJsonFile("appsettings.json", optional: false)
        .Build();
    var services = BuildAdHocServices(configuration);
    var sp = services.BuildServiceProvider();
    var loader = sp.GetRequiredService<ConfigLoader>();

    if (!File.Exists(jobsPath))
    {
        Console.Error.WriteLine($"Config file not found: {jobsPath}");
        return 1;
    }

    var config = loader.Load(jobsPath);
    Console.WriteLine($"Config: {jobsPath}");
    Console.WriteLine($"Total jobs: {config.Jobs.Count}");
    Console.WriteLine();
    Console.WriteLine($"{"NAME",-25} {"ENABLED",-8} {"SOURCE",-10} {"DEST",-8} {"CRON",-22} {"DESC"}");
    Console.WriteLine(new string('-', 95));
    foreach (var j in config.Jobs)
    {
        Console.WriteLine($"{j.Name,-25} {(j.Enabled ? "yes" : "no"),-8} {j.Source.Type,-10} {j.Destination.Type,-8} {j.Schedule?.Cron ?? "(manual)",-22} {j.Description ?? ""}");
    }
    return 0;
}

static async Task<int> ValidateConfigCommandAsync(string jobsPath)
{
    var configuration = new ConfigurationBuilder()
        .SetBasePath(AppContext.BaseDirectory)
        .AddJsonFile("appsettings.json", optional: false)
        .Build();
    var services = BuildAdHocServices(configuration);
    var sp = services.BuildServiceProvider();
    var loader = sp.GetRequiredService<ConfigLoader>();

    if (!File.Exists(jobsPath))
    {
        Console.Error.WriteLine($"Config file not found: {jobsPath}");
        return 1;
    }

    try
    {
        var config = loader.Load(jobsPath);
        Console.WriteLine($"Loaded {config.Jobs.Count} job(s) from {jobsPath}");
        var issues = await loader.ValidateAsync(config);
        if (issues.Count == 0)
        {
            Console.WriteLine("Validation: PASSED. All jobs are configured correctly.");
            return 0;
        }
        Console.WriteLine($"Validation: FAILED with {issues.Count} issue(s):");
        foreach (var i in issues) Console.WriteLine($"  - {i}");
        return 1;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"Config load error: {ex.Message}");
        return 1;
    }
}

static void PrintResult(SqlBackupAgent.Core.Models.BackupResult r)
{
    var status = r.Success ? "OK" : "FAIL";
    Console.WriteLine($"[{status}] {r.JobName}  ({r.Duration.TotalSeconds:F1}s, {r.TotalBytes / 1024.0 / 1024.0:F1} MB)");
    foreach (var f in r.Files)
        Console.WriteLine($"       - {f.Database}: {f.Path}");
    foreach (var e in r.Errors)
        Console.WriteLine($"       ERROR: {e}");
}
