# Building FlowTrace

## TL;DR

```cmd
update.cmd --source --revit 2024       :: build + install for Revit 2024
tools\Build-FlowTrace.ps1 -Revit 2024,2025 -Package
```

## One build, one Revit year

Revit's API changes every year, and its runtime changed for good in 2025 (.NET Framework 4.8 → .NET 8).
The add-in therefore builds **per year**, driven by `addin/Directory.Build.props`:

```cmd
dotnet build addin/FlowTrace.sln -c Release -p:RevitVersion=2024
dotnet build addin/FlowTrace.sln -c Release -p:RevitVersion=2025
```

| `RevitVersion` | Target framework | Output |
| --- | --- | --- |
| 2022, 2023, 2024 | `net48` | `addin/artifacts/Revit<year>/` |
| 2025, 2026 | `net8.0-windows` | `addin/artifacts/Revit<year>/` |

Default is `2024` so a bare `dotnet build` does something sensible.

## Revit API references

Two options, both supported:

**1. NuGet (default)** — no Revit install needed, which is what CI uses:

```xml
<PackageReference Include="Nice3point.Revit.Api.RevitAPI" Version="$(RevitApiVersion)" />
<PackageReference Include="Nice3point.Revit.Api.RevitAPIUI" Version="$(RevitApiVersion)" />
```

`RevitApiVersion` defaults to `<year>.0.0`. If a year's package version differs, override it:

```cmd
dotnet build addin/FlowTrace.sln -p:RevitVersion=2026 -p:RevitApiVersion=2026.1.0
```

**2. Installed Revit (offline)** — point at the Revit installation folder:

```cmd
dotnet build addin/FlowTrace.sln -p:RevitVersion=2024 -p:RevitApiDir="C:\Program Files\Autodesk\Revit 2024"
```

The references are `Private=false`, so Revit API assemblies are never copied into the output.

## Package contents

`tools\Build-FlowTrace.ps1 -Package` produces:

```
dist/Revit2024/FlowTrace.Revit.dll        staging folder (used by update.cmd --source)
dist/Revit2024/ACadSharp.dll              DWG reader (size tags read straight from the .dwg)
dist/Revit2024/System.Text.Json.dll       net48 dependency (plus System.Memory on net48)
dist/Revit2024/THIRD-PARTY-NOTICES-ACadSharp.txt  ACadSharp MIT licence
dist/FlowTrace-Revit2024-0.4.0.zip        release asset
dist/FlowTrace-Revit2024-0.4.0.zip.sha256 hash, verified by update.cmd
```

`ACadSharp` comes from NuGet (pinned in `addin/FlowTrace.Revit/FlowTrace.Revit.csproj`), so a machine
building the add-in needs a NuGet restore (`dotnet restore` runs as part of the build). The package is
delivered next to `FlowTrace.Revit.dll` and loaded by the add-in's own assembly resolver
(`App.ResolveFromAddinFolder`); a package without it fails `tools/Verify-Package.ps1`.

## CI

`.github/workflows/release.yml`:

* runs on every push to a `v*` tag and on manual dispatch;
* matrix over Revit 2022 – 2026 on `windows-latest`;
* uses the .NET 8 SDK (needed for the 2025+ targets) plus the framework reference assemblies package
  (so `net48` builds without Visual Studio);
* uploads a zip + hash per year and publishes one GitHub release containing all of them.

If a future Revit year needs a different API package version, pass `revitApiVersion` as a workflow
input rather than editing every job.

## Local development loop

```cmd
:: build + deploy to your machine, no git operations
update.cmd --source --no-pull --revit 2024

:: check the installed version and paths
update.cmd --check
```

Revit must be restarted between builds because it caches the manifest and the assembly at startup.
If you want faster iteration, point the manifest directly at `addin\artifacts\Revit2024\FlowTrace.Revit.dll`
— that is exactly what `--source` installs, so `--source --no-pull` is usually the fastest path.

## Verifying a package without Revit

```powershell
tools\Verify-Package.ps1 -Zip dist\FlowTrace-Revit2024-0.2.0.zip -Revit 2024
```

It checks the package structure (`FlowTrace.Revit.dll`, dependencies, `VERSION`), that the version
inside matches the file name, and that a generated manifest is well formed XML with the expected
`FullClassName`. That is the same check CI runs before publishing, so an incomplete package fails the
build instead of your Revit session. It does not try to load the assembly — that needs the Revit API,
which is only present on a Revit machine.
