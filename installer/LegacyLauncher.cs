using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows.Forms;

internal static class LegacyLauncher
{
    static void Start(string root, string name, string arguments)
    {
        using (Process.Start(new ProcessStartInfo(Path.Combine(root, name), arguments)
            { UseShellExecute = false, WorkingDirectory = root })) { }
    }

    [STAThread]
    static int Main()
    {
        string root = AppDomain.CurrentDomain.BaseDirectory;
        try { Start(root, "suki-desktop.exe", ""); }
        catch (Exception e)
        {
            MessageBox.Show(e.Message, "绮梦社", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
        try
        {
            Start(root, @"app\suki-desktop.Updater.exe", "--finish-legacy " + Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture));
            return 0;
        }
        catch (Exception) { return 1; }
    }
}
