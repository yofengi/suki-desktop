using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

[assembly: AssemblyTitle("绮梦社")]
[assembly: AssemblyProduct("绮梦社 Windows 客户端")]
internal static class Launcher
{
    [STAThread]
    static int Main()
    {
        var app = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "app");
        var command = Environment.CommandLine.TrimStart();
        bool quoted = false;
        int i = 0;
        for (; i < command.Length; i++) {
            if (command[i] == '"') quoted = !quoted;
            else if (!quoted && Char.IsWhiteSpace(command[i])) break;
        }
        try {
            using (Process.Start(new ProcessStartInfo(Path.Combine(app, "suki-desktop.exe"), command.Substring(i).TrimStart()) {
                WorkingDirectory = app, UseShellExecute = false
            })) { }
            return 0;
        } catch (Exception ex) {
            MessageBox.Show("无法启动绮梦社。请确认已完整安装或解压，且 app 文件夹与启动程序位于同一目录。\n\n" + ex.Message,
                            "绮梦社", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }
}
