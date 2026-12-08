# <img src="https://i.imgur.com/gVBGlQz.png" width="50" alt="DeskManager"> DeskManager

**Your Windows desktop, sorted.** DeskManager puts your icons into tidy grids that live right on the desktop, behind your windows.

[**Download for Windows**](https://github.com/SimpliAj/DeskManager/releases/latest/download/DeskManager-Setup.exe) · [Try it on the website](https://deskmanager.simpliaj.xyz/) · [What's new](https://github.com/SimpliAj/DeskManager/releases)

<img src="docs/images/desktop.webp" alt="A Windows 11 desktop with work apps, games, documents and pictures each in their own grid">

## ✨ Features

- **Grids:** hold Ctrl and drag on the desktop to draw one, then drop files in
- **Organize now:** sorts everything on your desktop into grids by type, with undo. Auto mode keeps sorting new files
- **Installed games:** a grid with your games from Steam, Epic, Xbox and other launchers. It's there from the start, updates itself and can sort by play time
- **Recent files and Screenshots:** grids that always show the newest ones
- **AI sessions:** continue your Claude Code and Codex sessions from the desktop, and see your Claude usage limits and when they reset
- **Docking:** drag a grid to any screen edge and it folds into a slim bar that opens when you point at it. Click its arrow to keep it open, double-click for all grids
- **Tabs:** drop one grid's title bar on another to combine them, drag the tabs into any order and give them a color or an icon
- **Overview:** Ctrl + Alt + F shows everything in your grids in one window and finds anything as you type
- **Peek:** Ctrl + Alt + Space brings all grids in front of your windows
- **Folder grids:** show any folder on the desktop, search its subfolders and drop files in to move them there
- **Privacy mode:** hides names and icons until you point at a grid
- **Icons or list:** show a grid as icons or as a list
- **Sorting:** by name, most used, least used, recently used, newest or type
- **Icons:** change the icon of anything in a grid
- **Recycle Bin:** hide or show it with a shortcut
- **Looks:** themes, light or dark to match Windows, your own colors saved as a theme, icon tint, icons without names
- **Spaces and saved layouts:** separate sets of grids, and arrangements you can return to
- **Updates:** tells you about new versions, shows what changed and installs them. Your settings stay as they are

You can see and change all shortcuts under Settings > Shortcuts.

| Sorts the mess for you | Folds away at the screen edge | Finds anything |
|---|---|---|
| <img src="docs/images/organize.webp" alt="The Organize page with a button that sorts all desktop files"> | <img src="docs/images/docking.webp" alt="A grid opened from the left edge of the screen"> | <img src="docs/images/search.webp" alt="The search window listing apps and files from all grids"> |

## 🗂️ Where your files are

While DeskManager runs, desktop files in a grid are kept in `%APPDATA%\DeskManager\Items`. They return to the desktop when you exit. Files from other folders stay where they are; the grid only links to them. The exception is a folder grid: files you drop in are moved to that folder, or copied if you hold Ctrl. Windows asks before replacing a file.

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
