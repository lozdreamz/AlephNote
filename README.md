# AlephNote [![Build status](https://ci.appveyor.com/api/projects/status/6od3qq5kpisd9l5t?svg=true)](https://ci.appveyor.com/project/Mikescher/alephnote-vqio1)

A lightweight desktop note editor with two storage providers.

- **Filesystem** synchronizes notes with Markdown files in a folder.
- **Headless** stores notes in the local repository without synchronization.

![AlephNote editor in local mode](docs/theme_default.png)

## Installation

Build the fork's `develop` branch using the [Windows development instructions](#development-on-windows).
The [upstream releases](https://github.com/Mikescher/AlephNote/releases/latest) and [upstream manual](https://github.com/Mikescher/AlephNote/wiki/) describe the original project.

> **Attention**  
> Sometimes Windows marks the zip-file as untrusted because you downloaded it from the web, and after extraction [all .exe and .dll files will be blocked](https://weblogs.asp.net/dixin/understanding-the-internet-file-blocking-and-unblocking). To prevent this please right-click on the zip file, go to the file properties and click there "Unblock". Then extract the archive.  
If you do the extraction first you have to do the unblocking on every single dll and exe file ([see also here for a better explanation wiht images](https://weblogs.asp.net/dixin/understanding-the-internet-file-blocking-and-unblocking))

## Development on Windows

Run development tools and agent harnesses directly on Windows. Use the same checkout for PowerShell and Visual Studio Community 2026. The build requires the .NET desktop development workload, the .NET Framework 4.8 targeting pack, and an initialized `Source/External/CSharpUtils` submodule.

Run these commands from the repository root in PowerShell. They build the solution with its plugins and run the FilesystemPlugin regression suite after a successful build.

```powershell
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$msbuild = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\Current\Bin\MSBuild.exe'
if (-not $msbuild) { throw 'MSBuild was not found.' }

& $msbuild .\Source\AlephNote.sln -restore -p:Configuration=Debug '-p:Platform=Any CPU' -verbosity:minimal
if ($LASTEXITCODE -ne 0) { throw "MSBuild failed with exit code $LASTEXITCODE." }

powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Data\Test-FilesystemPlugin.ps1
if ($LASTEXITCODE -ne 0) { throw "FilesystemPlugin checks failed with exit code $LASTEXITCODE." }
```

The build produces `Bin/Debug/AlephNote.App.exe`. The test script loads the built libraries in Windows PowerShell 5.1, uses synthetic files in the Windows temporary directory, and returns exit code 0 when all checks pass. Use `-BuildDirectory` to test a different build directory.

For a manual GUI check, open [the solution](Source/AlephNote.sln) in Visual Studio and build with `Debug / Any CPU`. Use a separate test profile with synthetic notes outside synced folders.

## Contribution

Contributions to the note editor and its storage providers are welcome.

Also anyone with an ounce of design talent: Feel free to improve the [website](https://mikescher.github.io/AlephNote/)...

Also there are probably a ton of spelling errors, any native english-speaker can probably fix a lot of smaller errors.

## System Requirements

Windows Version:
 - .NET Framework 4.8
 - Windows 7 or higher

Linux version
 - TBA

## Features

 - [X] Synchronization with a folder of Markdown files (Filesystem)
 - [X] Local note storage without synchronization (Headless)
 - [X] In-editor markdown rendering (similar to [qownnotes](http://www.qownnotes.org/))
 - [X] interactive highlighting of checkbox lists (e.g. TODO lists)
 - [X] clickable + highlighted links
 - [X] (optionally) backup all notes to local git repo (for backup / history)
 - [X] Drop files/text directly into app to create notes
 - [X] Sort notes into folders
 - [X] simulate folders for notes with remote provider that do not support folders (path is encoded in filename)
 - [X] Customizable shortcuts
 - [X] Readonly mode

## License

[MIT](https://github.com/Mikescher/AlephNote/blob/master/LICENSE)

