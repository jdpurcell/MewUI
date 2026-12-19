using System.Runtime.InteropServices;

using Aprillz.MewUI.Controls;
using Aprillz.MewUI.Input;

namespace Aprillz.MewUI.Platform.MacOS;

/// <summary>
/// A menu bar status item. AppKit runs on the main thread, which is the UI thread on macOS, so the item is created
/// there and its callbacks arrive there. The item's menu is rebuilt from the icon's <see cref="ContextMenu"/> each time
/// it opens; without a menu, a click on the item raises <see cref="TrayIcon.Click"/>.
/// </summary>
internal sealed unsafe partial class MacOSTrayIconBackend : ITrayIconBackend
{
    private const string TARGET_CLASS = "MewUITrayIconTarget";
    private const string BUTTON_CLICKED = "trayButtonClicked:";
    private const double VARIABLE_LENGTH = -1;
    private const double STATUS_ICON_POINTS = 18;
    private const double MENU_ICON_POINTS = 16;
    private const ulong RIGHT_MOUSE_DOWN = 3;
    private const ulong RIGHT_MOUSE_UP = 4;

    // The selectors are static entry points; each target object finds its backend here.
    private static readonly Dictionary<nint, MacOSTrayIconBackend> _byTarget = new();

    private readonly TrayIcon _trayIcon;
    private nint _statusItem;
    private readonly MacOSMenuBuilder _menu;
    private nint _target;
    private bool _disposed;

    public MacOSTrayIconBackend(TrayIcon trayIcon)
    {
        _trayIcon = trayIcon;
        try
        {
            nint statusBar = ObjC.MsgSend_nint(ObjC.GetClass("NSStatusBar"), ObjC.Sel("systemStatusBar"));
            // The status bar does not keep the item alive.
            _statusItem = ObjC.Retain(ObjC.MsgSend_nint_double(statusBar, ObjC.Sel("statusItemWithLength:"), VARIABLE_LENGTH));
            if (_statusItem == 0)
            {
                throw new InvalidOperationException("The status bar did not create an item.");
            }

            _target = ObjC.MsgSend_nint(ObjC.MsgSend_nint(TargetClass(), ObjC.Sel("alloc")), ObjC.Sel("init"));
            _byTarget[_target] = this;

            nint button = ObjC.MsgSend_nint(_statusItem, ObjC.Sel("button"));
            ObjC.MsgSend_void_nint_nint(button, ObjC.Sel("setTarget:"), _target);
            ObjC.MsgSend_void_nint_nint(button, ObjC.Sel("setAction:"), ObjC.Sel(BUTTON_CLICKED));

            _menu = new MacOSMenuBuilder(_ => _trayIcon.PrepareMenu()?.Menu,
                () => new NativeMenuSnapshot(Application.Current.CommandRouter, _trayIcon.CommandTarget, gestureWindow: null,
                    MENU_ICON_POINTS, MacOSInterop.GetScreenCoordinateScale()));

            Update();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Update()
    {
        if (_disposed)
        {
            return;
        }

        nint button = ObjC.MsgSend_nint(_statusItem, ObjC.Sel("button"));
        nint image = CreateStatusImage();
        ObjC.MsgSend_void_nint_nint(button, ObjC.Sel("setImage:"), image);
        if (image != 0)
        {
            ObjC.MsgSend_void(image, ObjC.Sel("release"));
        }

        ObjC.MsgSend_void_nint_nint(button, ObjC.Sel("setToolTip:"), ObjC.CreateNSString(_trayIcon.ToolTipText));

        // A status item with a menu opens it on a click; without one the click reaches the button's action.
        ObjC.MsgSend_void_nint_nint(_statusItem, ObjC.Sel("setMenu:"), _trayIcon.ContextMenu != null ? _menu.Handle : 0);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_statusItem != 0)
        {
            nint statusBar = ObjC.MsgSend_nint(ObjC.GetClass("NSStatusBar"), ObjC.Sel("systemStatusBar"));
            ObjC.MsgSend_void_nint_nint(statusBar, ObjC.Sel("removeStatusItem:"), _statusItem);
            ObjC.MsgSend_void(_statusItem, ObjC.Sel("release"));
            _statusItem = 0;
        }

        _menu?.Dispose();

        if (_target != 0)
        {
            _byTarget.Remove(_target);
            ObjC.MsgSend_void(_target, ObjC.Sel("release"));
            _target = 0;
        }
    }

    private void OnButtonClicked()
    {
        nint application = ObjC.MsgSend_nint(ObjC.GetClass("NSApplication"), ObjC.Sel("sharedApplication"));
        nint currentEvent = ObjC.MsgSend_nint(application, ObjC.Sel("currentEvent"));
        ulong eventType = currentEvent != 0 ? ObjC.MsgSend_ulong(currentEvent, ObjC.Sel("type")) : 0;
        var button = eventType is RIGHT_MOUSE_DOWN or RIGHT_MOUSE_UP ? MouseButton.Right : MouseButton.Left;
        _trayIcon.RaiseClick(Application.Current.PlatformHost.GetCursorScreenPosition(), button);
    }

    /// <summary>The status item image, retained; the application icon when the tray icon has none.</summary>
    private nint CreateStatusImage()
    {
        nint image = 0;
        double scale = MacOSInterop.GetScreenCoordinateScale();
        if (_trayIcon.Icon is IconSource source && source.TryGetPixels((int)Math.Round(STATUS_ICON_POINTS * scale), out var pixels))
        {
            image = MacOSMenuBuilder.CreateImage(pixels.Data, pixels.WidthPx, premultiplied: false, STATUS_ICON_POINTS, pixels.HeightPx);
        }

        if (image == 0)
        {
            nint application = ObjC.MsgSend_nint(ObjC.GetClass("NSApplication"), ObjC.Sel("sharedApplication"));
            nint applicationIcon = ObjC.MsgSend_nint(application, ObjC.Sel("applicationIconImage"));
            image = applicationIcon != 0 ? ObjC.MsgSend_nint(applicationIcon, ObjC.Sel("copy")) : 0;
        }

        if (image != 0)
        {
            ObjC.MsgSend_void_nint_size(image, ObjC.Sel("setSize:"), new NSSize(STATUS_ICON_POINTS, STATUS_ICON_POINTS));
            ObjC.MsgSend_void_nint_bool(image, ObjC.Sel("setTemplate:"), _trayIcon.IsMonochromeIcon);
        }

        return image;
    }

    private static nint TargetClass()
    {
        nint existing = ObjC.GetClass(TARGET_CLASS);
        if (existing != 0)
        {
            return existing;
        }

        nint targetClass = ObjC.AllocateClassPair(ObjC.GetClass("NSObject"), TARGET_CLASS);
        _ = ObjC.AddMethod(targetClass, ObjC.Sel(BUTTON_CLICKED), (nint)(delegate* unmanaged<nint, nint, nint, void>)&ButtonClicked, "v@:@");
        ObjC.RegisterClassPair(targetClass);
        return targetClass;
    }

    [UnmanagedCallersOnly]
    private static void ButtonClicked(nint self, nint selector, nint sender)
    {
        try
        {
            if (_byTarget.TryGetValue(self, out var backend))
            {
                backend.OnButtonClicked();
            }
        }
        catch (Exception ex)
        {
            Application.RouteLifecycleException(ex);
        }
    }
}
