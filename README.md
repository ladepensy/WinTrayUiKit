# WinTrayUiKit

Shared Win11 Slate WPF UI library for Windows system tray utility applications (`TaskbarSystemMonitor`, `DeviceBatteryMonitor`, `OLEDProtectorForGames`).

## Targets
- `net8.0-windows`
- `net10.0-windows`

## Features
- Unified Dark & Light theme palettes (`Themes/DarkTheme.xaml`, `Themes/LightTheme.xaml`) with 100% key parity (`*Brush` naming convention)
- Modern control templates (`Themes/Controls.xaml`) supporting dynamic theme hot-switching
- Themed context menu templates (`Themes/ContextMenuStyles.xaml`) supporting icons, checkmarks, gestures, submenus, and separators
- `ThemeManager` & `ThemePolicy` for `System` / `Light` / `Dark` mode resolution, live `SystemEvents.UserPreferenceChanged` tracking, and DWM titlebar / rounded corner integration (`DwmWindowHelper`)
- `FlyoutPlacementCalculator` for multi-monitor, DPI-aware flyout, detail popup, and context menu positioning
- `TrayContextMenuHost` for hosting WPF `ContextMenu` popups from WinForms `NotifyIcon` with reliable click-outside/Esc dismissal across PerMonitorV2 DPI monitors

## Usage

Add the resource dictionaries in `App.xaml`:

```xml
<Application.Resources>
    <ResourceDictionary>
        <ResourceDictionary.MergedDictionaries>
            <ResourceDictionary Source="pack://application:,,,/WinTrayUiKit;component/Themes/DarkTheme.xaml"/>
            <ResourceDictionary Source="pack://application:,,,/WinTrayUiKit;component/Themes/Controls.xaml"/>
            <ResourceDictionary Source="pack://application:,,,/WinTrayUiKit;component/Themes/ContextMenuStyles.xaml"/>
        </ResourceDictionary.MergedDictionaries>
    </ResourceDictionary>
</Application.Resources>
```

Apply theme and attach DWM window chrome:

```csharp
ThemeManager.ApplyTheme(ThemeMode.System);
ThemeManager.AttachWindowTheme(this);
```

Host a themed tray context menu:

```csharp
using var host = new TrayContextMenuHost();
var menu = TrayContextMenuHost.CreateThemedContextMenu();
host.Show(menu);
```
