# SqlBackupAgent

A Windows console + Windows Service application for scheduled backups of **Microsoft SQL Server** and **Firebase (Firestore)** databases to local or network folders. Inspired by [SQLBackupAndFTP](https://sqlbackupandftp.com/), implemented as a config-driven console application.

[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)
[![.NET](https://img.shields.io/badge/.NET-8.0-512BD4)](https://dotnet.microsoft.com/)
[![Platform](https://img.shields.io/badge/Platform-Windows-blue)](https://github.com/your-username/SqlBackupAgent)

## Features

- **Console application** — run ad-hoc backups from the command line
- **Windows Service** — runs in the background, no user login required
- **Sources**:
  - Microsoft SQL Server (full / differential / transaction-log backups via T-SQL `BACKUP DATABASE`)
  - Firebase Firestore (full collection exports to JSON)
- **Destinations**:
  - Local folder
  - UNC network share (`\\server\share\...`)
- **Scheduling**: cron expressions via Quartz.NET
- **Retention**: keep-last-N and keep-days policies
- **Logging**: Serilog with rolling daily file + console output

## Quick start

### Option A: Build from source (recommended for GitHub users)

Requires .NET 8 SDK.

```bash
git clone https://github.com/your-username/SqlBackupAgent.git
cd SqlBackupAgent
dotnet build -c Release

# Publish a self-contained Windows .exe (no .NET install needed on target)
dotnet publish src/SqlBackupAgent.App/SqlBackupAgent.App.csproj \
  -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true \
  -o .\publish
```

The output `.\publish\SqlBackupAgent.exe` is a single ~82 MB file with no external dependencies.

### Option B: Use pre-built binary

Download the latest release from the [Releases page](../../releases), unzip, and run.

## Command-line reference

| Command                          | Description                                                        |
|----------------------------------|--------------------------------------------------------------------|
| `SqlBackupAgent`                 | Start as Windows Service (or interactive console when launched manually) |
| `SqlBackupAgent run-job <name>`  | Run a single job by name                                           |
| `SqlBackupAgent run-all`         | Run all enabled jobs once                                          |
| `SqlBackupAgent list-jobs`       | List configured jobs and their schedules                           |
| `SqlBackupAgent validate-config` | Validate jobs.json syntax and engine-specific settings             |
| `SqlBackupAgent install-service` | Register and start the Windows Service (requires Administrator)    |
| `SqlBackupAgent uninstall-service` | Stop and remove the Windows Service (requires Administrator)     |

## Configuration

Edit `jobs.json` to define your backup jobs. See the [**jobs.json Reference Guide**](docs/jobs-json-reference-guide.docx) for the complete field reference, examples, cron cheat sheet, and troubleshooting.

Minimal example:

```json
{
  "jobs": [
    {
      "name": "mssql-daily-full",
      "enabled": true,
      "source": {
        "type": "mssql",
        "connectionString": "Server=localhost;Database=master;Integrated Security=True;TrustServerCertificate=True;",
        "backupType": "full",
        "databases": []
      },
      "destination": {
        "type": "local",
        "path": "C:\\Backups\\MSSQL",
        "fileNamePattern": "{job}_{db}_{date}_{time}.{ext}"
      },
      "schedule": { "cron": "0 0 2 * * ?" },
      "retention": { "keepLast": 7 }
    }
  ]
}
```

### Key concepts

- **`{job}` `{db}` `{date}` `{time}` `{ext}`** — placeholders in `fileNamePattern`
- **Quartz cron** — 6-field expressions. `?` required in either day-of-month OR day-of-week.
- **Retention** — applied per (job, database, extension) tuple after each successful run
- **`workingDirectory`** — optional; defaults to the destination folder. SQL Server service account must have write access.

## SQL Server permission requirements

SQL Server's `BACKUP DATABASE` command writes the .bak file from the **SQL Server service account** (typically `NT SERVICE\MSSQLSERVER`), not from SqlBackupAgent's account. Grant it write access to the destination folder:

```powershell
icacls "C:\Backups\MSSQL" /grant "NT SERVICE\MSSQLSERVER:(OI)(CI)F" /T
```

For **remote SQL Servers**, the destination must be a UNC share reachable from the SQL Server's service account. See the [Reference Guide](docs/jobs-json-reference-guide.docx) Section 6 for the full pattern.

## Project structure

```
SqlBackupAgent/
├── SqlBackupAgent.sln
├── README.md
├── LICENSE
├── .gitignore
├── docs/
│   └── jobs-json-reference-guide.docx
└── src/
    ├── SqlBackupAgent.Core/              # Reusable core library
    │   ├── Models/                       # BackupJob, Source, Destination, Schedule, Result
    │   ├── BackupEngines/                # IBackupEngine, SqlServerBackupEngine, FirebaseBackupEngine
    │   ├── Destinations/                 # IDestination, LocalNetworkDestination
    │   ├── Configuration/                # ConfigLoader, BackupConfig
    │   └── Scheduler/                    # BackupJobRunner, QuartzBackupJob, QuartzSchedulerInitializer
    └── SqlBackupAgent.App/               # Console + Windows Service host
        ├── Program.cs                    # CLI: run-job | run-all | list-jobs | validate-config | install-service
        ├── BackupHostedService.cs        # Initializes Quartz scheduler at service startup
        ├── ServiceInstallerHelper.cs     # Windows Service install/uninstall via sc.exe
        ├── appsettings.json              # Logging + service config
        └── jobs.json                     # Backup job definitions (user-edited)
```

## Building from source

### Prerequisites

- .NET 8 SDK ([download](https://dotnet.microsoft.com/download/dotnet/8.0))
- Windows, Linux, or macOS for development
- Windows for the production service (the app uses `Microsoft.Extensions.Hosting.WindowsServices`)

### Build

```bash
# Restore + build
dotnet build

# Run ad-hoc commands (any OS)
dotnet run --project src/SqlBackupAgent.App -- list-jobs
dotnet run --project src/SqlBackupAgent.App -- validate-config
dotnet run --project src/SqlBackupAgent.App -- run-job mssql-daily-full

# Publish self-contained Windows .exe
dotnet publish src/SqlBackupAgent.App/SqlBackupAgent.App.csproj \
  -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true \
  -o .\publish
```

### Run as Windows Service

```powershell
# Build the binary (see above), then:
cd .\publish
.\SqlBackupAgent.exe install-service
Get-Service SqlBackupAgent
```

To uninstall:
```powershell
.\SqlBackupAgent.exe uninstall-service
```

## Extending

### Add a new source engine (e.g. MySQL)

1. Implement `IBackupEngine` in a new class under `src/SqlBackupAgent.Core/BackupEngines/`
2. Register it in `Program.cs`:
   ```csharp
   builder.Services.AddSingleton<IBackupEngine, MySqlBackupEngine>();
   ```
3. Use `"type": "mysql"` in `jobs.json`

### Add a new destination (e.g. S3)

1. Implement `IDestination` under `src/SqlBackupAgent.Core/Destinations/`
2. Register it in `Program.cs`:
   ```csharp
   builder.Services.AddSingleton<IDestination, S3Destination>();
   ```
3. Use `"type": "s3"` in `jobs.json`

The `IDestination` interface is just 3 methods:

```csharp
public interface IDestination
{
    string DestinationType { get; }
    Task ValidateAsync(JobDestination destination, CancellationToken ct = default);
    Task<string> StoreAsync(string sourceFilePath, string database, BackupJob job, CancellationToken ct = default);
}
```

## Roadmap

- [ ] Email notifications on success/failure
- [ ] AES-256 backup encryption
- [ ] ZIP compression of backup files
- [ ] Firebase RTDB export
- [ ] FTP/SFTP destination
- [ ] Cloud destinations (S3, Azure Blob, Google Drive)
- [ ] Web dashboard for status monitoring (SaaS mode — see [docs/saas-roadmap.md](docs/saas-roadmap.md))

## Contributing

Pull requests welcome! Please:

1. Fork the repo and create a feature branch (`git checkout -b feature/amazing-feature`)
2. Make your changes
3. Ensure `dotnet build` succeeds with 0 warnings
4. Run `dotnet test` if you added tests
5. Open a PR with a clear description

See [CONTRIBUTING.md](CONTRIBUTING.md) for details.

## License

MIT — see [LICENSE](LICENSE). Use freely for personal and commercial projects.
