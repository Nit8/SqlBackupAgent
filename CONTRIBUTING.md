# Contributing to SqlBackupAgent

Thanks for your interest in contributing! This document covers the basics.

## Development setup

### Prerequisites

- .NET 8 SDK
- Windows, Linux, or macOS
- (Optional) Visual Studio 2022, Rider, or VS Code

### Get the code

```bash
git clone https://github.com/your-username/SqlBackupAgent.git
cd SqlBackupAgent
dotnet restore
```

### Build

```bash
dotnet build
```

Should complete with 0 warnings, 0 errors.

### Run ad-hoc

```bash
# From the solution root:
dotnet run --project src/SqlBackupAgent.App -- list-jobs
dotnet run --project src/SqlBackupAgent.App -- validate-config
dotnet run --project src/SqlBackupAgent.App -- run-job mssql-daily-full
```

## Code style

- C# 12, .NET 8
- `ImplicitUsings` enabled — don't add redundant `using System;` etc.
- `Nullable` enabled — never suppress nullability warnings
- File-scoped namespaces (not block-scoped)
- 4-space indentation
- `private readonly` fields use `_camelCase` naming
- XML doc comments on all public members

## Project conventions

### Adding a new backup engine

1. Create a new file under `src/SqlBackupAgent.Core/BackupEngines/` named `<Name>BackupEngine.cs`
2. Implement `IBackupEngine`
3. Register the class in `src/SqlBackupAgent.App/Program.cs`:
   ```csharp
   builder.Services.AddSingleton<IBackupEngine, YourEngine>();
   ```
4. Add a sample job to `jobs.json` demonstrating the new source type (with `"enabled": false`)
5. Update `docs/jobs-json-reference-guide.docx` (regenerate via `scripts/generate-jobs-json-guide-v2.js`)

### Adding a new destination

1. Create a new file under `src/SqlBackupAgent.Core/Destinations/` named `<Name>Destination.cs`
2. Implement `IDestination`
3. Register the class in `src/SqlBackupAgent.App/Program.cs`
4. Update docs

### Tests

There are no unit tests yet (planned for v1.1). If you add tests:

- Place them in `tests/SqlBackupAgent.Core.Tests/`
- Use xUnit + FluentAssertions
- Name tests `MethodName_StateUnderTest_ExpectedBehavior`
- Run with `dotnet test`

## Submitting changes

1. Fork the repo and create a feature branch:
   ```bash
   git checkout -b feature/amazing-feature
   ```
2. Make your changes. Keep commits focused — one logical change per commit.
3. Write clear commit messages:
   ```
   Add S3Destination with multipart upload support

   Implements IDestination for Amazon S3, supporting:
   - Standard upload for files < 5 MB
   - Multipart upload for files >= 5 MB with resumable parts
   - Server-side encryption (SSE-S3) by default

   Closes #42
   ```
4. Ensure `dotnet build` succeeds with 0 warnings
5. Push to your fork and open a Pull Request against `main`
6. In the PR description, explain:
   - What changed and why
   - Any breaking changes (rare — these need a major version bump)
   - How you tested

## Reporting bugs

Open a GitHub Issue with:

- SqlBackupAgent version (or git commit hash)
- OS and .NET version
- SQL Server / Firebase version
- The exact `jobs.json` you used (redact credentials!)
- The full error message and stack trace from `logs/sqlbackupagent-YYYYMMDD.log`
- Steps to reproduce

## Security disclosures

If you find a security vulnerability, **DO NOT open a public issue**. Email security@your-domain instead. We'll acknowledge within 48 hours and work with you on a fix.

## Code of conduct

Be excellent to each other. Harassment of any kind will not be tolerated.
