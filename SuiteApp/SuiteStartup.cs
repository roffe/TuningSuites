using System;
using System.Globalization;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using NLog;
using SuiteApp.Services;
using SuiteApp.ViewModels;
using SuiteApp.Views;
using TrionicCANLib.API;

namespace SuiteApp;

/// <summary>The program's start (frmMain_Load / frmMain_Shown): its main window, the library's questions as dialogs, then the file.</summary>
public static class SuiteStartup
{
    /// <summary>
    /// Negative numbers with a plain '-' in every locale, as the old suites showed them on Windows: ICU (Linux, macOS) gives
    /// Swedish, Norwegian and Finnish a typographic minus (U+2212). Called first in Main, so every thread formats with it.
    /// </summary>
    public static void UseHyphenMinus()
    {
        if (CultureInfo.CurrentCulture.NumberFormat.NegativeSign == "-") return;
        var culture = (CultureInfo)CultureInfo.CurrentCulture.Clone();
        culture.NumberFormat.NegativeSign = "-";
        CultureInfo.CurrentCulture = CultureInfo.DefaultThreadCurrentCulture = culture;
    }

    public static void Start(IClassicDesktopStyleApplicationLifetime desktop, MainWindowViewModel vm, SuiteWindow window)
    {
        Attach(desktop, vm, window);

        // the old suites start maximized; restored, the window still fits a small screen with its title bar on it
        if (window.Screens.Primary is { } screen)
        {
            var area = screen.WorkingArea.Size.ToSize(screen.Scaling);
            window.Width = Math.Min(window.Width, area.Width * 0.9);
            window.Height = Math.Min(window.Height, area.Height * 0.9);
        }
        window.WindowState = WindowState.Maximized;

        // WinForms showed an unexpected exception and carried on, Avalonia ends the app and every unsaved map with it; told in the
        // main window
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            e.Handled = true;
            if (desktop.MainWindow?.DataContext is not MainWindowViewModel current) return;
            LogManager.GetLogger(current.GetType().FullName!).Error(e.Exception);
            current.ShowInfo(e.Exception.Message);
        };

        string[] args = desktop.Args ?? [];
        window.Opened += async (_, _) =>
        {
            await WhenMaximizedAsync(window);
            await vm.StartupAsync(args);
            await window.View.CheckForUpdatesAsync(true);
        };
    }

    /// <summary>
    /// X11 maximizes after Opened. A dialog before that (a question about the file opened at start) disables the window at its
    /// restored size, and KWin leaves it maximized without its maximize and close buttons.
    /// </summary>
    private static async Task WhenMaximizedAsync(Window window)
    {
        // still the restored size: the state reads Normal until the window manager has maximized it
        if (window.ClientSize != new Size(window.Width, window.Height)) return;
        var sized = new TaskCompletionSource();
        EventHandler<SizeChangedEventArgs> changed = (_, _) => sized.TrySetResult();
        window.SizeChanged += changed;
        await Task.WhenAny(sized.Task, Task.Delay(2000));
        window.SizeChanged -= changed;
    }

    /// <summary>The window as the main one, the library's questions asked in it.</summary>
    public static void Attach(IClassicDesktopStyleApplicationLifetime desktop, MainWindowViewModel vm, SuiteWindow window)
    {
        SymbolNumberConverter.Hex = vm.Settings.ShowAddressesInHex;
        window.DataContext = vm;
        desktop.MainWindow = window;

        // the cores and TrionicCANLib ask from worker threads, the dialog runs on the UI thread meanwhile
        UserPrompt.YesNo = (text, caption) => Dialogs.Wait(() => Dialogs.YesNo(window, text, caption));
        UserPrompt.Notify = (text, caption) => Dialogs.Wait(async () => { await Dialogs.Info(window, text, caption); return true; });
    }
}
