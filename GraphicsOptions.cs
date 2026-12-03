using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;
using Windows.Devices.Display.Core;
using Windows.Graphics;

namespace Hearthroom;

internal sealed partial class Preferences {
    public bool HardwareAccelerationEnabled { get; set; } = true;
    public string GraphicsAdapterId { get; set; } = "";
}

internal sealed record GraphicsAdapterOption(string Id, string Name, DisplayAdapterId Luid, uint DeviceId);

internal static class GraphicsOptions {
    static readonly GraphicsAdapterOption Automatic = new("", "自动", default, 0);
    internal static IReadOnlyList<GraphicsAdapterOption> Adapters => AvailableAdapters();

    internal static CoreWebView2EnvironmentOptions EnvironmentOptions(Preferences prefs) {
        if (!prefs.HardwareAccelerationEnabled) return new() { AdditionalBrowserArguments = "--disable-gpu" };
        if (string.IsNullOrEmpty(prefs.GraphicsAdapterId)) return null;
        var adapter = Adapters.FirstOrDefault(a => string.Equals(a.Id, prefs.GraphicsAdapterId, StringComparison.OrdinalIgnoreCase));
        if (adapter == null) return null;
        return new() { AdditionalBrowserArguments = FormattableString.Invariant(
            $"--use-angle=d3d11 --use-adapter-luid={adapter.Luid.HighPart},{adapter.Luid.LowPart}") };
    }

    static IReadOnlyList<GraphicsAdapterOption> AvailableAdapters() {
        var result = new List<GraphicsAdapterOption> { Automatic };
        try {
            using var manager = DisplayManager.Create(DisplayManagerOptions.None);
            foreach (var adapter in manager.GetCurrentAdapters()) {
                try {
                    var name = HardwareName(adapter);
                    if (name != null && !string.IsNullOrEmpty(adapter.DeviceInterfacePath))
                        result.Add(new(adapter.DeviceInterfacePath, name, adapter.Id, adapter.PciDeviceId));
                } catch (COMException) { }
            }
        } catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or InvalidOperationException) { }
        return result;
    }

    const int AdapterRegistryInfo = 8, AdapterType = 15;
    const uint RenderSupported = 1, SoftwareDevice = 4, ComputeOnly = 1 << 11;

    [StructLayout(LayoutKind.Sequential)]
    struct OpenAdapter { internal uint Low; internal int High; internal uint Handle; }
    [StructLayout(LayoutKind.Sequential)]
    struct AdapterQuery { internal uint Handle; internal int Type; internal IntPtr Data; internal uint Size; }

    [DllImport("gdi32.dll")] static extern int D3DKMTOpenAdapterFromLuid(ref OpenAdapter adapter);
    [DllImport("gdi32.dll")] static extern int D3DKMTQueryAdapterInfo(ref AdapterQuery query);
    [DllImport("gdi32.dll")] static extern int D3DKMTCloseAdapter(ref uint handle);

    static string HardwareName(DisplayAdapter display) {
        var adapter = new OpenAdapter { Low = display.Id.LowPart, High = display.Id.HighPart };
        if (D3DKMTOpenAdapterFromLuid(ref adapter) != 0) return null;
        const int registryBytes = 4 * 260 * sizeof(char);
        IntPtr buffer = IntPtr.Zero;
        try {
            buffer = Marshal.AllocHGlobal(registryBytes);
            var query = new AdapterQuery { Handle = adapter.Handle, Type = AdapterType, Data = buffer, Size = sizeof(uint) };
            if (D3DKMTQueryAdapterInfo(ref query) != 0) return null;
            uint flags = (uint)Marshal.ReadInt32(buffer);
            if ((flags & (RenderSupported | SoftwareDevice | ComputeOnly)) != RenderSupported) return null;
            query.Type = AdapterRegistryInfo;
            query.Size = registryBytes;
            if (D3DKMTQueryAdapterInfo(ref query) == 0) {
                var name = Marshal.PtrToStringUni(buffer, 260).Split('\0')[0].Trim();
                if (name.Length > 0) return name;
            }
            return $"显示适配器 ({display.PciVendorId:X4}:{display.PciDeviceId:X4})";
        } finally {
            Marshal.FreeHGlobal(buffer);
            D3DKMTCloseAdapter(ref adapter.Handle);
        }
    }
}
