using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Hearthroom;

internal static class MachineInstaller {
    const uint OpenReparsePoint = 0x00200000;
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, IntPtr security,
        FileMode mode, uint flags, IntPtr template);

    sealed class DirectoryLocks : Stack<SafeFileHandle>, IDisposable {
        public void Dispose() { while (TryPop(out var handle)) handle.Dispose(); }
    }
    internal static IDisposable LockDirectories(string directory) {
        var parents = new Stack<DirectoryInfo>();
        for (var dir = new DirectoryInfo(directory); dir != null; dir = dir.Parent) parents.Push(dir);
        var locks = new DirectoryLocks();
        try {
            // 启动安装器期间固定路径中的目录。
            const uint listDirectory = 1, backupSemantics = 0x02000000;
            foreach (var dir in parents) {
                var handle = CreateFileW(dir.FullName, listDirectory, FileShare.Read, IntPtr.Zero, FileMode.Open,
                    backupSemantics | OpenReparsePoint, IntPtr.Zero);
                locks.Push(handle);
                if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
                if ((File.GetAttributes(dir.FullName) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("安装包目录不能包含链接。");
            }
            return locks;
        } catch { locks.Dispose(); throw; }
    }
    internal static FileStream OpenPackage(string path) {
        const uint genericRead = 0x80000000, overlapped = 0x40000000;
        var handle = CreateFileW(path, genericRead, FileShare.Read, IntPtr.Zero, FileMode.Open, overlapped | OpenReparsePoint, IntPtr.Zero);
        try {
            if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException("安装包不能是文件链接。");
            return new FileStream(handle, FileAccess.Read, 81920, true);
        } catch { handle.Dispose(); throw; }
    }
    internal static void RequireStandardUser() {
        using var identity = WindowsIdentity.GetCurrent();
        if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            throw new InvalidOperationException("请先以普通权限重新打开绮梦社，再安装更新。");
    }
    internal static async Task StartAsync(string package, CancellationToken cancel) {
        RequireStandardUser();
        if (!DesktopUpdates.IsMachineInstall()) throw new InvalidOperationException("安装位置已变更，请重新打开客户端。");
        string token = Guid.NewGuid().ToString("N");
        using var identity = WindowsIdentity.GetCurrent();
        var access = new EventWaitHandleSecurity();
        access.AddAccessRule(new EventWaitHandleAccessRule(identity.User, EventWaitHandleRights.FullControl, AccessControlType.Allow));
        var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        access.AddAccessRule(new EventWaitHandleAccessRule(admins, EventWaitHandleRights.Modify, AccessControlType.Allow));
        using var ready = EventWaitHandleAcl.Create(false, EventResetMode.ManualReset, @"Local\SukiDesktop.Update." + token,
            out var created, access);
        if (!created) throw new IOException("无法创建安装确认事件。");
        var start = new ProcessStartInfo(package) { UseShellExecute = true, WorkingDirectory = Environment.SystemDirectory };
        foreach (var arg in new[] { "/SILENT", "/SP-", "/NORESTART", "/SUKIUPDATE=" + token, "/SUKIPID=" + Environment.ProcessId })
            start.ArgumentList.Add(arg);
        using var setup = await Task.Run(() => Process.Start(start), cancel).ConfigureAwait(false);
        if (setup == null) throw new IOException("Windows 未能启动安装程序。");
        var timer = Stopwatch.StartNew();
        while (!setup.HasExited) {
            if (ready.WaitOne(0)) return;
            if (timer.Elapsed >= TimeSpan.FromMinutes(5)) throw new TimeoutException("等待安装确认超时，客户端仍保持打开。");
            await Task.Delay(150, cancel).ConfigureAwait(false);
        }
        throw new IOException("安装程序已退出或被取消，客户端仍保持打开。");
    }
}
