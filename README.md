# AlephNote [![Build status](https://ci.appveyor.com/api/projects/status/6od3qq5kpisd9l5t?svg=true)](https://ci.appveyor.com/project/Mikescher/alephnote-vqio1)

A lightweight desktop note editor with two storage providers.

- **Filesystem** synchronizes notes with Markdown files in a folder.
- **Headless** stores notes in the local repository without synchronization.

![AlephNote editor in local mode](docs/theme_default.png)

## Installation

Open [the solution](Source/AlephNote.sln) from the fork's develop branch in Visual Studio 2026. Unload AlephNote.Eto and build AlephNote.App.
The [upstream releases](https://github.com/Mikescher/AlephNote/releases/latest) and [upstream manual](https://github.com/Mikescher/AlephNote/wiki/) describe the original project.

> **Attention**  
> Sometimes Windows marks the zip-file as untrusted because you downloaded it from the web, and after extraction [all .exe and .dll files will be blocked](https://weblogs.asp.net/dixin/understanding-the-internet-file-blocking-and-unblocking). To prevent this please right-click on the zip file, go to the file properties and click there "Unblock". Then extract the archive.  
If you do the extraction first you have to do the unblocking on every single dll and exe file ([see also here for a better explanation wiht images](https://weblogs.asp.net/dixin/understanding-the-internet-file-blocking-and-unblocking))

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

