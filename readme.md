# <img src="https://i.imgur.com/gVBGlQz.png" width="50" alt="DeskManager"> DeskManager

**Your Windows desktop, sorted.** DeskManager puts your icons into tidy grids that live right on the desktop, behind your windows.

[**Download for Windows**](https://github.com/SimpliAj/DeskManager/releases/latest/download/DeskManager-Setup.exe) · [Try it on the website](https://deskmanager.simpliaj.xyz/) · [What's new](https://github.com/SimpliAj/DeskManager/releases)

<img src="docs/images/desktop.webp" alt="A Windows 11 desktop with games, work apps, projects and pictures each in their own grid">

## ✨ Features

- **Grids:** hold Ctrl and drag on the desktop to draw one, then drop files in
- **Organize now:** sorts everything on your desktop into grids by type, with undo. Auto mode keeps sorting new files
- **Docking:** drag a grid to any screen edge and it folds into a slim bar that opens when you point at it
- **Tabs:** drop one grid's title bar on another to combine them, each with its own label color
- **Search:** Ctrl + Alt + F finds anything in your grids
- **Peek:** Ctrl + Alt + Space brings all grids in front of your windows
- **Folder grids:** show any folder on the desktop, move through its subfolders and filter by name
- **Sorting:** by name, most used, least used, recently used, newest or type
- **Looks:** themes, your own colors, icon tint, icons without names
- **Spaces and saved layouts:** separate sets of grids, and arrangements you can return to
- **Updates:** tells you about new versions, shows what changed and installs them

You can see and change all shortcuts under Settings > Shortcuts.

| Sorts the mess for you | Folds away at the screen edge | Finds anything |
|---|---|---|
| <img src="docs/images/organize.webp" alt="The Organize page with a button that sorts all desktop files"> | <img src="docs/images/docking.webp" alt="A grid opened from the left edge of the screen"> | <img src="docs/images/search.webp" alt="The search window listing apps and files from all grids"> |

## 🗂️ Where your files are

While DeskManager runs, desktop files in a grid are kept in `%APPDATA%\DeskManager\Items`. They return to the desktop when you exit. Files from other folders are never moved; the grid only links to them. DeskManager never overwrites or deletes your files.

## 🚀 Installation

Download `DeskManager-Setup.exe` from the [latest release](https://github.com/SimpliAj/DeskManager/releases). Needs Windows 10 or later and the .NET 8 Desktop Runtime.

## 🛠️ Building from source

```powershell
dotnet test DeskManager.Tests
dotnet run --project DeskManager -- --data C:\Temp\dm-test   # separate settings and a pretend desktop
.\build-installer.ps1                                     # needs Inno Setup 6
```

| Option | What it does |
|---|---|
| `--settings` | Opens the settings |
| `--quit` | Closes a running DeskManager and returns all files |
| `--data <folder>` | Runs a separate copy for testing |

---

## 🤝 Contributing

Contributions are welcome! Please follow these guidelines:

1. Fork the repository
2. Create a feature branch
3. Make your changes
4. Submit a pull request

---
