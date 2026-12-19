using System.Runtime.InteropServices;

using Aprillz.MewUI;
using Aprillz.MewUI.Controls;

namespace MewUI.WindowAutomationTest;

[TestClass]
[DoNotParallelize]
public sealed class MacMainMenuTests
{
    [TestMethod]
    [OSCondition(OperatingSystems.OSX)]
    public async Task MainMenu_TracksKeyWindowAndRunsApplicationShortcutsWithoutWindows()
    {
        if (!RealAppSession.IsAvailable)
        {
            Assert.Inconclusive("Needs the macOS main-thread runner.");
            return;
        }

        await RealAppSession.RunAsync(async () =>
        {
            var app = Application.Current;
            var open = new Command("menu.open", "_Open");
            var save = new Command("menu.save", "_Save");
            var file = new Menu().Item(open).Item(save);
            int opens = 0, saves = 0, installs = 0;
            using var registration = app.Commands.Register(open, () => opens++);
            app.InputMap.Map(open, new KeyGesture(Key.O, ModifierKeys.Primary));
            var window = new Window { Title = "Menu document" };
            window.Commands.Register(save, () => saves++);
            nint nsApp = Send(objc_getClass("NSApplication"), Sel("sharedApplication"));
            try
            {
                app.SetMacOSMainMenu(new MacOSMainMenu("Test")
                    .Menu("File", file)
                    .WindowMenu()
                    .HelpMenu(new Menu())
                    .OnNativeMenuCreated(handle =>
                    {
                        installs++;
                        Assert.AreEqual(Send(nsApp, Sel("mainMenu")), handle);
                    }));

                Assert.AreEqual(1, installs);
                Assert.AreNotEqual(0, Send(nsApp, Sel("windowsMenu")));
                Assert.AreNotEqual(0, Send(nsApp, Sel("helpMenu")));
                Assert.IsFalse(SaveEnabled(nsApp));

                window.Show();
                window.Activate();
                await Task.Delay(500);
                Assert.IsTrue(SaveEnabled(nsApp));

                // Change the structure and then the state of an existing nested item.
                var check = new MenuItem("Pin", open).IsCheckable();
                var icon = new IconTemplate(static _ => new Border { Background = Color.Black });
                file.Separator().SubMenu("Recent", new Menu().Add(check).Add(new MenuItem(open).Icon(icon)));
                Refresh(FileMenu(nsApp));
                nint recent = Send(Item(FileMenu(nsApp), 3), Sel("submenu"));
                Assert.AreNotEqual(0, Send(Item(recent, 1), Sel("image")));
                check.IsChecked = true;
                Refresh(FileMenu(nsApp));
                Assert.AreEqual((nint)1, Send(Item(recent, 0), Sel("state")));

                file.Items.RemoveAt(3);
                Refresh(FileMenu(nsApp));
                Send(FileMenu(nsApp), Sel("performActionForItemAtIndex:"), 1);
                await Task.Delay(100);
                Assert.AreEqual(1, saves);

                // The same input map also handles this key in MewUI. Only one path should run.
                PostCommandKey(nsApp, Send(Item(FileMenu(nsApp), 0), Sel("keyEquivalent")), 31);
                await Task.Delay(200);
                Assert.AreEqual(1, opens);

                window.SetMacOSMainMenu(new MacOSMainMenu("Test").Menu("Document", new Menu()));
                await Task.Delay(100);
                Assert.AreEqual("Document", Title(Item(Send(nsApp, Sel("mainMenu")), 1)));
                window.Close();
                await Task.Delay(300);
                Assert.AreEqual(2, installs);
                Assert.IsFalse(SaveEnabled(nsApp));

                // A newly bound shortcut must work without reopening the menu first.
                var key = Send(Item(FileMenu(nsApp), 0), Sel("keyEquivalent"));
                app.InputMap.Unmap(open);
                Refresh(FileMenu(nsApp));
                app.InputMap.Map(open, new KeyGesture(Key.O, ModifierKeys.Primary));
                PostCommandKey(nsApp, key, 31);
                await Task.Delay(200);
                Assert.AreEqual(2, opens);
            }
            finally
            {
                app.SetMacOSMainMenu(null);
                app.InputMap.Unmap(open);
                window.Close();
            }
        });
    }

    [TestMethod]
    [OSCondition(OperatingSystems.OSX)]
    public async Task MainMenu_ProviderFollowsTheCommandWindowWithoutReinstallingTheBar()
    {
        if (!RealAppSession.IsAvailable)
        {
            Assert.Inconclusive("Needs the macOS main-thread runner.");
            return;
        }

        await RealAppSession.RunAsync(async () =>
        {
            var app = Application.Current;
            var first = new Window { Title = "Standard" };
            var second = new Window { Title = "Scientific" };
            var command = new Command("menu.mode", "Mode");
            int installs = 0, runs = 0;
            bool check = false;
            second.Commands.Register(command, () => runs++);
            app.InputMap.Map(command, new KeyGesture(Key.O, ModifierKeys.Primary));

            Menu? View(Window? window)
            {
                if (window == null)
                {
                    return null;
                }

                var menu = new Menu().Add(new MenuItem(window.Title, command).IsCheckable().IsChecked(check));
                return window == second ? menu.Item("Hex", command) : menu;
            }

            nint nsApp = Send(objc_getClass("NSApplication"), Sel("sharedApplication"));
            try
            {
                app.SetMacOSMainMenu(new MacOSMainMenu("Test")
                    .Menu("_View__Mode", View)
                    .OnNativeMenuCreated(_ => installs++));
                nint root = Send(nsApp, Sel("mainMenu"));
                nint title = Item(root, 1);
                Assert.AreEqual("View_Mode", Title(title));
                nint view = Send(title, Sel("submenu"));
                Assert.AreEqual((nint)0, Send(view, Sel("numberOfItems")));

                first.Show();
                first.Activate();
                await Task.Delay(300);
                Refresh(view);
                Assert.AreEqual("Standard", Title(Item(view, 0)));
                Assert.AreEqual((nint)0, Send(Item(view, 0), Sel("isEnabled")));

                second.Show();
                second.Activate();
                await Task.Delay(300);
                // Match the new window's shortcut before the user opens View.
                PostCommandKey(nsApp, Send(Item(view, 0), Sel("keyEquivalent")), 31);
                await Task.Delay(200);
                Assert.AreEqual(1, runs);
                Assert.AreEqual("Scientific", Title(Item(view, 0)));
                Assert.AreEqual("Hex", Title(Item(view, 1)));
                check = true;
                Refresh(view);
                Assert.AreEqual((nint)1, Send(Item(view, 0), Sel("state")));

                first.Activate();
                await Task.Delay(300);
                Refresh(view);
                Assert.AreEqual((nint)1, Send(view, Sel("numberOfItems")));
                Assert.AreEqual("Standard", Title(Item(view, 0)));
                Assert.AreEqual(1, installs);
                Assert.AreEqual(root, Send(nsApp, Sel("mainMenu")));
            }
            finally
            {
                app.SetMacOSMainMenu(null);
                app.InputMap.Unmap(command);
                second.Close();
                first.Close();
            }
        });
    }

    [TestMethod]
    [OSCondition(OperatingSystems.OSX)]
    public async Task MainMenu_PendingKeySequenceTakesPriorityOverMenuShortcut()
    {
        if (!RealAppSession.IsAvailable)
        {
            Assert.Inconclusive("Needs the macOS main-thread runner.");
            return;
        }

        await RealAppSession.RunAsync(async () =>
        {
            var app = Application.Current;
            var window = new Window { Title = "Menu key sequence" };
            var open = new Command("menu.open", "Open");
            var openFolder = new Command("menu.openFolder", "Open Folder");
            var cmdO = new KeyGesture(Key.O, ModifierKeys.Primary);
            int opens = 0, folders = 0;
            window.Commands.Register(open, () => opens++);
            window.Commands.Register(openFolder, () => folders++);
            window.InputMap.Map(open, cmdO);
            window.InputMap.Map(openFolder, new KeySequence(new KeyGesture(Key.K, ModifierKeys.Primary), cmdO));

            try
            {
                window.Show();
                window.Activate();
                await Task.Delay(300);
                app.SetMacOSMainMenu(new MacOSMainMenu("Test").Menu("File", new Menu().Item(open)));
                nint nsApp = Send(objc_getClass("NSApplication"), Sel("sharedApplication"));
                PostCommandKey(nsApp, SendString(objc_getClass("NSString"), Sel("stringWithUTF8String:"), "k"), 40);
                await Task.Delay(200);
                Assert.IsNotNull(window.PendingKeySequence);

                PostCommandKey(nsApp, Send(Item(FileMenu(nsApp), 0), Sel("keyEquivalent")), 31);
                await Task.Delay(200);
                Assert.AreEqual(0, opens, "The menu consumed the second stroke of ⌘K, ⌘O.");
                Assert.AreEqual(1, folders);
                Assert.IsNull(window.PendingKeySequence);

                PostCommandKey(nsApp, Send(Item(FileMenu(nsApp), 0), Sel("keyEquivalent")), 31);
                await Task.Delay(200);
                Assert.AreEqual(1, opens);
            }
            finally
            {
                app.SetMacOSMainMenu(null);
                window.Close();
            }
        });
    }

    [TestMethod]
    [OSCondition(OperatingSystems.OSX)]
    public async Task MainMenu_QuitCanBeCancelled()
    {
        if (!RealAppSession.IsAvailable)
        {
            Assert.Inconclusive("Needs the macOS main-thread runner.");
            return;
        }

        await RealAppSession.RunAsync(async () =>
        {
            var app = Application.Current;
            int requests = 0;
            void Cancel(ShutdownRequestedEventArgs args)
            {
                requests++;
                args.Cancel = true;
            }

            app.ShutdownRequested += Cancel;
            try
            {
                app.SetMacOSMainMenu(new MacOSMainMenu("Test"));
                nint nsApp = Send(objc_getClass("NSApplication"), Sel("sharedApplication"));
                nint application = Send(Item(Send(nsApp, Sel("mainMenu")), 0), Sel("submenu"));
                nint quit = Send(application, Sel("indexOfItemWithTarget:andAction:"), 0, Sel("terminate:"));
                Assert.IsGreaterThanOrEqualTo((nint)0, quit);
                PostCommandKey(nsApp, Send(Item(application, (int)quit), Sel("keyEquivalent")), 12);
                await Task.Delay(200);
                Assert.AreEqual(1, requests);
            }
            finally
            {
                app.ShutdownRequested -= Cancel;
                app.SetMacOSMainMenu(null);
            }
        });
    }

    private static void PostCommandKey(nint nsApp, nint key, ushort code)
    {
        nint ev = KeyEvent(objc_getClass("NSEvent"),
            Sel("keyEventWithType:location:modifierFlags:timestamp:windowNumber:context:characters:charactersIgnoringModifiers:isARepeat:keyCode:"),
            10, default, 1UL << 20, 0, 0, 0, key, key, false, code);
        PostEvent(nsApp, Sel("postEvent:atStart:"), ev, true);
    }

    private static void Refresh(nint menu)
    {
        Send(Send(menu, Sel("delegate")), Sel("menuNeedsUpdate:"), menu);
        Send(menu, Sel("update"));
    }

    private static bool SaveEnabled(nint app)
    {
        nint menu = FileMenu(app);
        Refresh(menu);
        const nint CommandMask = 1 << 20;
        Assert.AreEqual(CommandMask, Send(Item(menu, 0), Sel("keyEquivalentModifierMask")),
            "Open should display ⌘O both with and without a key window.");
        nint save = Item(menu, 1);
        Assert.AreEqual("Save", Title(save));
        return Send(save, Sel("isEnabled")) != 0;
    }

    private static nint FileMenu(nint app) => Send(Item(Send(app, Sel("mainMenu")), 1), Sel("submenu"));
    private static nint Item(nint menu, int index) => Send(menu, Sel("itemAtIndex:"), index);
    private static string? Title(nint item) => Marshal.PtrToStringUTF8(Send(Send(item, Sel("title")), Sel("UTF8String")));

    private readonly record struct NativePoint(double X, double Y);
    private const string OBJC = "/usr/lib/libobjc.A.dylib";
    [DllImport(OBJC)] private static extern nint objc_getClass(string name);
    [DllImport(OBJC, EntryPoint = "sel_registerName")] private static extern nint Sel(string name);
    [DllImport(OBJC, EntryPoint = "objc_msgSend")] private static extern nint Send(nint receiver, nint selector, nint arg = 0, nint arg2 = 0);
    [DllImport(OBJC, EntryPoint = "objc_msgSend")] private static extern nint SendString(nint receiver, nint selector, string value);
    [DllImport(OBJC, EntryPoint = "objc_msgSend")] private static extern void PostEvent(nint app, nint selector, nint ev, [MarshalAs(UnmanagedType.I1)] bool first);
    [DllImport(OBJC, EntryPoint = "objc_msgSend")]
    private static extern nint KeyEvent(nint cls, nint selector, ulong type, NativePoint location,
        ulong flags, double time, nint window, nint context, nint characters, nint ignoringModifiers,
        [MarshalAs(UnmanagedType.I1)] bool repeat, ushort keyCode);
}
