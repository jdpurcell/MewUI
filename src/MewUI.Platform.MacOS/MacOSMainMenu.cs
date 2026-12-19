using System.Runtime.CompilerServices;

using Aprillz.MewUI.Controls;

namespace Aprillz.MewUI;

/// <summary>
/// A native macOS menu bar. Compose the top level before installing it. The menus themselves
/// are read again when opened, with commands resolved against the key window or the application.
/// </summary>
public sealed class MacOSMainMenu(string applicationName)
{
    internal string Name { get; } = applicationName ?? throw new ArgumentNullException(nameof(applicationName));
    internal Menu ApplicationItems { get; private set; } = new();
    internal bool IncludeServices { get; private set; } = true;
    internal List<(string Title, Func<Window?, Menu?> Items, string? Setter)> Menus { get; } = [];
    internal Action<nint>? Customize { get; private set; }

    /// <summary>Adds app-specific items such as About and Settings before Services, Hide and Quit.</summary>
    public MacOSMainMenu ApplicationMenu(Menu items, bool includeServices = true)
    {
        ArgumentNullException.ThrowIfNull(items);
        ApplicationItems = items;
        IncludeServices = includeServices;
        return this;
    }

    /// <summary>Adds a top-level menu.</summary>
    public MacOSMainMenu Menu(string title, Menu items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return Menu(title, _ => items);
    }

    /// <summary>
    /// Supplies the menu for the command-routing window, or null when no window is available.
    /// Called on installation, menu updates and shortcut lookup. Returning null leaves the menu empty.
    /// </summary>
    public MacOSMainMenu Menu(string title, Func<Window?, Menu?> items)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(items);
        Menus.Add((title, items, null));
        return this;
    }

    /// <summary>Registers a menu with AppKit to list the application's windows.</summary>
    public MacOSMainMenu WindowMenu(Menu? items = null, string title = "Window")
    {
        ArgumentNullException.ThrowIfNull(title);
        Menus.Add((title, _ => items, "setWindowsMenu:"));
        return this;
    }

    /// <summary>Registers the Help menu with AppKit.</summary>
    public MacOSMainMenu HelpMenu(Menu items, string title = "Help")
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(title);
        Menus.Add((title, _ => items, "setHelpMenu:"));
        return this;
    }

    /// <summary>
    /// Runs on the UI thread after each installation. The NSMenu handle is borrowed for the
    /// callback only. Do not release it or replace the delegates of MewUI-managed menus.
    /// </summary>
    public MacOSMainMenu OnNativeMenuCreated(Action<nint> customize)
    {
        ArgumentNullException.ThrowIfNull(customize);
        Customize = customize;
        return this;
    }
}

/// <summary>Native macOS menu bar registration.</summary>
public static class MacOSMainMenuExtensions
{
    private static readonly ConditionalWeakTable<Window, MacOSMainMenu> _overrides = new();

    /// <summary>Sets the application menu bar on the UI thread. Pass null to remove it.</summary>
    public static void SetMacOSMainMenu(this Application app, MacOSMainMenu? menu)
    {
        ArgumentNullException.ThrowIfNull(app);
        var host = Platform.MacOS.MacOSPlatformHost.RunningHost;
        if (host == null || app != Application.Current || !app.Dispatcher!.IsOnUIThread)
        {
            throw new InvalidOperationException("Set the main menu on the running macOS application's UI thread.");
        }

        host.SetMainMenu(menu);
    }

    /// <summary>Overrides the application menu while this window is key. Pass null to inherit it again.</summary>
    public static void SetMacOSMainMenu(this Window window, MacOSMainMenu? menu)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (menu == null)
        {
            _overrides.Remove(window);
        }
        else
        {
            _overrides.AddOrUpdate(window, menu);
        }
    }

    internal static MacOSMainMenu? GetOverride(Window? window)
        => window != null && _overrides.TryGetValue(window, out var menu) ? menu : null;
}
