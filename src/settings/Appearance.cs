// Gives the settings window the colors Windows is set to: a contrast theme, or else the light or dark
// app mode. Theme.xaml uses the colors by name only, so a change exchanges one resource dictionary.

using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Threading;
using Microsoft.Win32;

static class Appearance
{
    static ResourceDictionary palette;

    internal static object LoadXaml(string name)
    {
        using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
        {
            return XamlReader.Load(stream);
        }
    }

    internal static string Current()
    {
        return SystemParameters.HighContrast ? "HighContrast" : AppsUseLightTheme() ? "Light" : "Dark";
    }

    internal static void Apply(string name)
    {
        var dictionaries = Application.Current.Resources.MergedDictionaries;
        var colors = (ResourceDictionary)LoadXaml("Palette." + name + ".xaml");
        dictionaries.Add(colors);
        dictionaries.Remove(palette);
        palette = colors;
    }

    // Follows changes in Windows until the window is closed.
    internal static void Follow(Window window)
    {
        string shown = Current();
        window.SourceInitialized += delegate { SetTitleBar(window, shown); };
        Action refresh = delegate
        {
            string name = Current();
            // One contrast theme can follow another, so that palette is always read again.
            if (name != shown || name == "HighContrast")
            {
                shown = name;
                Apply(name);
                SetTitleBar(window, name);
            }
        };
        // Later, on the window's thread: WPF then has read the new system colors, too.
        UserPreferenceChangedEventHandler changed = delegate
        {
            window.Dispatcher.BeginInvoke(DispatcherPriority.Background, refresh);
        };
        SystemEvents.UserPreferenceChanged += changed;
        window.Closed += delegate { SystemEvents.UserPreferenceChanged -= changed; };
    }

    static bool AppsUseLightTheme()
    {
        object value = Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1);
        return !(value is int) || (int)value != 0;
    }

    static void SetTitleBar(Window window, string name)
    {
        const int UseImmersiveDarkMode = 20;
        int dark = name == "Dark" ? 1 : 0;
        DwmSetWindowAttribute(new WindowInteropHelper(window).Handle, UseImmersiveDarkMode, ref dark, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
