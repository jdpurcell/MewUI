using Aprillz.MewUI.Controls;

namespace Aprillz.MewUI.Platform.MacOS;

/// <summary>Owns the installed NSApplication menu and its AppKit-managed submenus.</summary>
internal sealed class MacOSMainMenuBackend(MacOSPlatformHost host, MacOSMainMenu defaultMenu) : IDisposable
{
    private readonly nint _app = ObjC.MsgSend_nint(ObjC.GetClass("NSApplication"), ObjC.Sel("sharedApplication"));
    private readonly List<MacOSMenuBuilder> _menus = new();
    private MacOSMainMenu? _installed;
    private nint _main;

    public void Sync()
    {
        var menu = MacOSMainMenuExtensions.GetOverride(host.MenuWindow) ?? defaultMenu;
        if (menu == _installed)
        {
            return;
        }

        Clear();
        _installed = menu;
        _main = MacOSMenuBuilder.CreateMenu();
        nint application = AddMenu(menu.Name, _ => menu.ApplicationItems);
        if (menu.ApplicationItems.Items.Count > 0)
        {
            Separator(application);
        }

        if (menu.IncludeServices)
        {
            nint services = MacOSMenuBuilder.CreateMenu(autoEnable: true);
            AddItem(application, "Services", submenu: services);
            ObjC.MsgSend_void_nint_nint(_app, ObjC.Sel("setServicesMenu:"), services);
            ObjC.MsgSend_void(services, ObjC.Sel("release"));
            Separator(application);
        }

        AddItem(application, $"Hide {menu.Name}", "hide:", "h");
        AddItem(application, "Hide Others", "hideOtherApplications:", "h", option: true);
        AddItem(application, "Show All", "unhideAllApplications:");
        Separator(application);
        AddItem(application, $"Quit {menu.Name}", "terminate:", "q");

        foreach (var (title, items, setter) in menu.Menus)
        {
            AccessKeyHelper.TryParse(title, out _, out string displayTitle);
            nint submenu = AddMenu(displayTitle, items);
            if (setter != null)
            {
                ObjC.MsgSend_void_nint_nint(_app, ObjC.Sel(setter), submenu);
            }
        }

        ObjC.MsgSend_void_nint_nint(_app, ObjC.Sel("setMainMenu:"), _main);
        menu.Customize?.Invoke(_main);
    }

    private nint AddMenu(string title, Func<Window?, Menu?> items)
    {
        // Let AppKit validate its own actions. Our target supplies validation for managed items.
        var builder = new MacOSMenuBuilder(items, Capture, autoEnable: true);
        _menus.Add(builder);
        builder.Update();
        AddItem(_main, title, submenu: builder.Handle);
        return builder.Handle;
    }

    private NativeMenuSnapshot Capture()
    {
        var window = host.MenuWindow;
        var router = window?.CommandRouter ?? Application.Current.CommandRouter;
        return new NativeMenuSnapshot(router, router.CaptureTarget(), window, 16, MacOSInterop.GetScreenCoordinateScale());
    }

    private static void Separator(nint menu)
        => ObjC.MsgSend_void_nint_nint(menu, ObjC.Sel("addItem:"),
            ObjC.MsgSend_nint(ObjC.GetClass("NSMenuItem"), ObjC.Sel("separatorItem")));

    private static void AddItem(nint menu, string title, string? action = null, string key = "", nint submenu = 0, bool option = false)
    {
        nint item = MacOSMenuBuilder.CreateItem(title, action == null ? 0 : ObjC.Sel(action), key);
        if (option)
        {
            const ulong CommandOption = (1UL << 20) | (1UL << 19);
            ObjC.MsgSend_void_nint_ulong(item, ObjC.Sel("setKeyEquivalentModifierMask:"), CommandOption);
        }

        ObjC.MsgSend_void_nint_nint(menu, ObjC.Sel("addItem:"), item);
        if (submenu != 0)
        {
            ObjC.MsgSend_void_nint_nint(submenu, ObjC.Sel("setTitle:"), ObjC.CreateNSString(title));
            ObjC.MsgSend_void_nint_nint(item, ObjC.Sel("setSubmenu:"), submenu);
        }

        ObjC.MsgSend_void(item, ObjC.Sel("release"));
    }

    public bool PerformKeyEquivalent(nint ev)
    {
        // AppKit can skip menuNeedsUpdate: if the previous snapshot had no matching shortcut.
        var snapshot = Capture();
        foreach (var menu in _menus)
        {
            menu.Update(snapshot);
        }

        return ObjC.MsgSend_bool_nint(_main, ObjC.Sel("performKeyEquivalent:"), ev);
    }

    public void Dispose() => Clear();

    private void Clear()
    {
        if (_main == 0)
        {
            return;
        }

        ObjC.MsgSend_void_nint_nint(_app, ObjC.Sel("setWindowsMenu:"), 0);
        ObjC.MsgSend_void_nint_nint(_app, ObjC.Sel("setHelpMenu:"), 0);
        ObjC.MsgSend_void_nint_nint(_app, ObjC.Sel("setServicesMenu:"), 0);
        ObjC.MsgSend_void_nint_nint(_app, ObjC.Sel("setMainMenu:"), 0);
        ObjC.MsgSend_void(_main, ObjC.Sel("release"));
        _main = 0;
        foreach (var menu in _menus)
        {
            menu.Dispose();
        }

        _menus.Clear();
        _installed = null;
    }
}
