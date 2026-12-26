# windows-dock

A macOS-style dock for Windows, written in C# / WPF (.NET 9).

## Features

- Translucent dock centered at the bottom of the screen, above the taskbar
- Icon magnification that follows the cursor, with a name label above the hovered icon
- Pinned apps, plus a section for running apps that aren't pinned (shown after a separator)
- A running dot under each app that has open windows
- Click an app to launch it (it bounces), bring it to the front, or minimize it if it's already in front
- Shift+click or middle-click opens a new instance
- Right-click an app for its window list, New Window, Keep in Dock / Remove from Dock, Show in File Explorer, and Quit
- Drag `.exe`, `.lnk`, folders or files onto the dock to pin them
- Drag a pinned icon sideways to reorder it, or up off the dock to remove it
- Drag a running app into the pinned area to pin it there
- Recycle Bin at the end: click to open, right-click to empty
- A gear at the end of the dock opens **Dock Settings**. Changes apply immediately:
  - display, and which edge (bottom, left, right, top)
  - icon size, magnification on/off and amount
  - auto-hide (touch the screen edge to reveal the dock)
  - show running apps, show Recycle Bin, start at sign-in
- Right-click the dock background or the gear for Dock Settings, Reload Settings, and Quit
- Hidden from Alt+Tab, and never takes focus from the app you're using

## Build and run

```powershell
dotnet run --project src/WindowsDock
```

Publish a single exe:

```powershell
dotnet publish src/WindowsDock -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true
```

## Settings

`%APPDATA%\WindowsDock\config.json` is created on first run:

```json
{
  "display": null,
  "position": "bottom",
  "autoHide": false,
  "iconSize": 52,
  "magnificationEnabled": true,
  "magnification": 1.9,
  "showRunningApps": true,
  "showRecycleBin": true,
  "pinned": [
    { "name": "File Explorer", "path": "C:\\Windows\\explorer.exe", "exe": null }
  ]
}
```

`path` is what gets launched. `exe` is optional: it names the executable used to detect running windows, and it is filled in automatically when you drop a `.lnk` onto the dock. After editing the file, use **Reload Settings** from the dock's right-click menu.

For the most Mac-like setup, turn on *Automatically hide the taskbar* in Windows Settings.

Errors are logged to `%APPDATA%\WindowsDock\error.log`.

## Code layout

| File | Purpose |
|---|---|
| `MainWindow.xaml(.cs)` | Dock window, layout, magnification, clicks, menus, drag and drop |
| `SettingsWindow.xaml(.cs)` | Dock Settings window |
| `Interop/Monitors.cs` | Lists displays with work areas and DPI |
| `DockItem.cs` | Item model and the icon view (size, running dot, bounce) |
| `DockConfig.cs` | Settings file and pinned-app entries |
| `Interop/WindowTracker.cs` | Lists Alt+Tab-style top-level windows and their executables |
| `Interop/ShellIcons.cs` | Loads 256px shell icons through `IShellItemImageFactory` |
| `Interop/ShellLink.cs` | Resolves `.lnk` targets |
| `Interop/Native.cs` | Win32 P/Invoke declarations |

## Known limitations and ideas

- Store/UWP apps hosted in `ApplicationFrameHost` (Settings, Calculator) are not shown as running apps yet. Mapping them needs the window's AppUserModelID.
- The dock doesn't reserve screen space, so maximized windows extend underneath it. Use auto-hide, or reserve space with an app bar (planned).
- Shortcuts with no file target (some Store and shell shortcuts) can show a blank icon, and apps that only ship small icons look small.
- The dock stays above fullscreen apps. Hiding it when a fullscreen app is in front is a planned improvement.
- The background is a translucent tint, not a true blur (WPF layered windows can't use acrylic).

## License

[MIT](LICENSE)
