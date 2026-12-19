using System.Runtime.InteropServices;

using Aprillz.MewUI.Controls;
using Aprillz.MewUI.Input;

namespace Aprillz.MewUI.Platform.MacOS;

/// <summary>Builds a native menu from a fresh command snapshot whenever AppKit requests an update.</summary>
internal sealed unsafe partial class MacOSMenuBuilder : IDisposable
{
    private const string OBJC = "/usr/lib/libobjc.A.dylib";
    private const string CORE_FOUNDATION = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string CORE_GRAPHICS = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    private const string TARGET_CLASS = "MewUIMenuTarget";
    private const string ITEM_CHOSEN = "mewMenuItemChosen:";
    private const string MENU_NEEDS_UPDATE = "menuNeedsUpdate:";
    private const uint ALPHA_PREMULTIPLIED_FIRST = 2;
    private const uint ALPHA_FIRST = 4;
    private const uint BYTE_ORDER_32_LITTLE = 2 << 12;

    private static readonly Dictionary<nint, MacOSMenuBuilder> _byTarget = new();
    private readonly Func<Window?, Menu?> _getMenu;
    private readonly Func<NativeMenuSnapshot> _capture;
    // Retained in depth-first order. A leaf's tag indexes this list, independent of AppKit insertions.
    private readonly List<(nint Handle, NativeMenuEntry Entry)> _items = new();
    private readonly nint _target;

    public nint Handle { get; }

    public MacOSMenuBuilder(Func<Window?, Menu?> getMenu, Func<NativeMenuSnapshot> capture, bool autoEnable = false)
    {
        _getMenu = getMenu;
        _capture = capture;
        Handle = CreateMenu(autoEnable);
        _target = ObjC.MsgSend_nint(ObjC.MsgSend_nint(TargetClass(), ObjC.Sel("alloc")), ObjC.Sel("init"));
        _byTarget.Add(_target, this);
        ObjC.MsgSend_void_nint_nint(Handle, ObjC.Sel("setDelegate:"), _target);
    }

    public void Dispose()
    {
        ObjC.MsgSend_void_nint_nint(Handle, ObjC.Sel("setDelegate:"), 0);
        ClearItems();
        ObjC.MsgSend_void(Handle, ObjC.Sel("release"));
        _byTarget.Remove(_target);
        ObjC.MsgSend_void(_target, ObjC.Sel("release"));
    }

    public void Update(NativeMenuSnapshot? snapshot = null)
    {
        snapshot ??= _capture();
        var model = _getMenu(snapshot.Window);
        if (!_byTarget.ContainsKey(_target))
        {
            return; // A tray MenuOpening handler disposed the icon.
        }

        IReadOnlyList<NativeMenuEntry> entries = model == null ? [] : snapshot.Read(model);
        int index = 0;
        if (UpdateItems(entries, ref index) && index == _items.Count)
        {
            return;
        }

        ClearItems();
        InsertEntries(Handle, entries);
    }

    private void ClearItems()
    {
        // Keep AppKit's own items (including the windows list) when the model changes shape.
        foreach (var (item, _) in _items)
        {
            if (ObjC.MsgSend_nint(item, ObjC.Sel("menu")) == Handle)
            {
                ObjC.MsgSend_void_nint_nint(Handle, ObjC.Sel("removeItem:"), item);
            }

            ObjC.MsgSend_void(item, ObjC.Sel("release"));
        }

        _items.Clear();
    }

    private bool UpdateItems(IReadOnlyList<NativeMenuEntry> entries, ref int index)
    {
        foreach (var entry in entries)
        {
            if (index >= _items.Count || _items[index].Entry.Kind != entry.Kind ||
                _items[index].Entry.Children.Count != entry.Children.Count)
            {
                return false;
            }

            var (item, previous) = _items[index];
            _items[index++] = (item, entry);
            if (entry.Kind != NativeMenuEntryKind.Separator)
            {
                Apply(item, entry, previous);
                if (entry.Children.Count > 0 && !UpdateItems(entry.Children, ref index))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private void InsertEntries(nint menu, IReadOnlyList<NativeMenuEntry> entries)
    {
        int index = 0;
        foreach (var entry in entries)
        {
            bool submenu = entry.Kind == NativeMenuEntryKind.SubMenu;
            nint item = entry.Kind == NativeMenuEntryKind.Separator
                ? ObjC.Retain(ObjC.MsgSend_nint(ObjC.GetClass("NSMenuItem"), ObjC.Sel("separatorItem")))
                : CreateItem(entry.Text, submenu ? 0 : ObjC.Sel(ITEM_CHOSEN));
            int tag = _items.Count;
            _items.Add((item, entry));
            if (entry.Kind != NativeMenuEntryKind.Separator)
            {
                Apply(item, entry, null);
                if (submenu)
                {
                    nint child = CreateMenu();
                    InsertEntries(child, entry.Children);
                    ObjC.MsgSend_void_nint_nint(item, ObjC.Sel("setSubmenu:"), child);
                    ObjC.MsgSend_void(child, ObjC.Sel("release"));
                }
                else
                {
                    ObjC.MsgSend_void_nint_nint(item, ObjC.Sel("setTarget:"), _target);
                    ObjC.MsgSend_void_nint_nint(item, ObjC.Sel("setTag:"), tag);
                }
            }

            ObjC.MsgSend_void_nint_long_long(menu, ObjC.Sel("insertItem:atIndex:"), item, index++);
        }
    }

    private static void Apply(nint item, NativeMenuEntry entry, NativeMenuEntry? previous)
    {
        if (previous != null && previous.Text != entry.Text)
        {
            ObjC.MsgSend_void_nint_nint(item, ObjC.Sel("setTitle:"), ObjC.CreateNSString(entry.Text));
        }

        if (previous?.IsEnabled != entry.IsEnabled)
        {
            ObjC.MsgSend_void_nint_bool(item, ObjC.Sel("setEnabled:"), entry.IsEnabled);
        }

        if (previous?.IsChecked != entry.IsChecked)
        {
            ObjC.MsgSend_void_nint_nint(item, ObjC.Sel("setState:"), entry.IsChecked ? 1 : 0);
        }

        if (previous?.Gesture != entry.Gesture)
        {
            string key = string.Empty;
            ulong mask = 0;
            if (entry.Gesture is KeyGesture gesture)
            {
                MacOSKeyEquivalents.TryGet(gesture, out key, out mask);
            }

            ObjC.MsgSend_void_nint_nint(item, ObjC.Sel("setKeyEquivalent:"), ObjC.CreateNSString(key));
            ObjC.MsgSend_void_nint_ulong(item, ObjC.Sel("setKeyEquivalentModifierMask:"), mask);
        }

        if (previous?.Icon != entry.Icon)
        {
            nint image = entry.Icon is NativeMenuIcon icon
                ? CreateImage(icon.PremultipliedBgra, icon.PixelSize, true, icon.PixelSize / icon.Scale)
                : 0;
            if (image != 0)
            {
                ObjC.MsgSend_void_nint_bool(image, ObjC.Sel("setTemplate:"), entry.Icon!.IsGlyph);
            }

            ObjC.MsgSend_void_nint_nint(item, ObjC.Sel("setImage:"), image);
            ObjC.MsgSend_void(image, ObjC.Sel("release"));
        }
    }

    private NativeMenuEntry? FindItem(nint sender)
    {
        long tag = ObjC.MsgSend_long(sender, ObjC.Sel("tag"));
        return tag >= 0 && tag < _items.Count && _items[(int)tag].Handle == sender ? _items[(int)tag].Entry : null;
    }

    public static nint CreateItem(string title, nint action, string key = "")
        => InitMenuItem(ObjC.MsgSend_nint(ObjC.GetClass("NSMenuItem"), ObjC.Sel("alloc")),
            ObjC.Sel("initWithTitle:action:keyEquivalent:"), ObjC.CreateNSString(title), action, ObjC.CreateNSString(key));

    /// <summary>A retained image of BGRA pixels shown at <paramref name="points"/> points wide.</summary>
    public static nint CreateImage(byte[] bgra, int width, bool premultiplied, double points, int height = 0)
    {
        if (height <= 0)
        {
            height = width;
        }

        nint colorSpace = CGColorSpaceCreateDeviceRGB();
        nint data;
        fixed (byte* bytes = bgra)
        {
            data = CFDataCreate(0, bytes, width * height * 4);
        }

        nint provider = CGDataProviderCreateWithCFData(data);
        uint bitmapInfo = (premultiplied ? ALPHA_PREMULTIPLIED_FIRST : ALPHA_FIRST) | BYTE_ORDER_32_LITTLE;
        nint cgImage = CGImageCreate((nuint)width, (nuint)height, 8, 32, (nuint)(width * 4), colorSpace, bitmapInfo,
            provider, 0, false, 0);
        CGDataProviderRelease(provider);
        CFRelease(data);
        CGColorSpaceRelease(colorSpace);
        if (cgImage == 0)
        {
            return 0;
        }

        nint image = InitWithCGImage(ObjC.MsgSend_nint(ObjC.GetClass("NSImage"), ObjC.Sel("alloc")),
            ObjC.Sel("initWithCGImage:size:"), cgImage, new NSSize(points, points * height / width));
        CGImageRelease(cgImage);
        return image;
    }

    public static nint CreateMenu(bool autoEnable = false)
    {
        nint menu = ObjC.MsgSend_nint(ObjC.MsgSend_nint(ObjC.GetClass("NSMenu"), ObjC.Sel("alloc")), ObjC.Sel("init"));
        ObjC.MsgSend_void_nint_bool(menu, ObjC.Sel("setAutoenablesItems:"), autoEnable);
        return menu;
    }

    private static nint TargetClass()
    {
        nint existing = ObjC.GetClass(TARGET_CLASS);
        if (existing != 0)
        {
            return existing;
        }

        nint targetClass = ObjC.AllocateClassPair(ObjC.GetClass("NSObject"), TARGET_CLASS);
        _ = ObjC.AddMethod(targetClass, ObjC.Sel(ITEM_CHOSEN), (nint)(delegate* unmanaged<nint, nint, nint, void>)&ItemChosen, "v@:@");
        _ = ObjC.AddMethod(targetClass, ObjC.Sel("validateMenuItem:"), (nint)(delegate* unmanaged<nint, nint, nint, byte>)&ValidateItem, "c@:@");
        _ = ObjC.AddMethod(targetClass, ObjC.Sel(MENU_NEEDS_UPDATE), (nint)(delegate* unmanaged<nint, nint, nint, void>)&MenuNeedsUpdate, "v@:@");
        ObjC.RegisterClassPair(targetClass);
        return targetClass;
    }

    [UnmanagedCallersOnly]
    private static byte ValidateItem(nint self, nint selector, nint sender)
        => _byTarget.TryGetValue(self, out var builder) && builder.FindItem(sender)?.IsEnabled == true ? (byte)1 : (byte)0;

    [UnmanagedCallersOnly]
    private static void ItemChosen(nint self, nint selector, nint sender)
    {
        try
        {
            if (_byTarget.TryGetValue(self, out var builder) && builder.FindItem(sender) is { IsEnabled: true } entry)
            {
                builder._capture().Invoke(entry);
            }
        }
        catch (Exception ex)
        {
            // An exception must not unwind into AppKit's frames.
            Application.RouteLifecycleException(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void MenuNeedsUpdate(nint self, nint selector, nint menu)
    {
        try
        {
            if (_byTarget.TryGetValue(self, out var backend) && menu == backend.Handle)
            {
                backend.Update();
            }
        }
        catch (Exception ex)
        {
            Application.RouteLifecycleException(ex);
        }
    }

    [LibraryImport(OBJC, EntryPoint = "objc_msgSend")]
    private static partial nint InitMenuItem(nint receiver, nint selector, nint title, nint action, nint keyEquivalent);

    [LibraryImport(OBJC, EntryPoint = "objc_msgSend")]
    private static partial nint InitWithCGImage(nint receiver, nint selector, nint cgImage, NSSize size);

    [LibraryImport(CORE_GRAPHICS)]
    private static partial nint CGColorSpaceCreateDeviceRGB();

    [LibraryImport(CORE_GRAPHICS)]
    private static partial void CGColorSpaceRelease(nint colorSpace);

    [LibraryImport(CORE_FOUNDATION)]
    private static partial nint CFDataCreate(nint allocator, byte* bytes, nint length);

    [LibraryImport(CORE_FOUNDATION)]
    private static partial void CFRelease(nint value);

    [LibraryImport(CORE_GRAPHICS)]
    private static partial nint CGDataProviderCreateWithCFData(nint data);

    [LibraryImport(CORE_GRAPHICS)]
    private static partial void CGDataProviderRelease(nint provider);

    [LibraryImport(CORE_GRAPHICS)]
    private static partial nint CGImageCreate(nuint width, nuint height, nuint bitsPerComponent, nuint bitsPerPixel,
        nuint bytesPerRow, nint colorSpace, uint bitmapInfo, nint provider, nint decode,
        [MarshalAs(UnmanagedType.U1)] bool shouldInterpolate, int intent);

    [LibraryImport(CORE_GRAPHICS)]
    private static partial void CGImageRelease(nint image);
}
