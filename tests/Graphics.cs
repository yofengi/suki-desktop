using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace Hearthroom;

public partial class Shell {
    async Task CheckGraphics() {
        var adapters = GraphicsOptions.Adapters;
        if (adapters[0].Id != "" || adapters.Select(x => x.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != adapters.Count)
            throw new Exception("Invalid graphics adapter list");
        var directory = Directory.CreateDirectory(Path.Combine(dataFolder, "GraphicsSmoke")).FullName;
        var settings = Preferences.Read(directory);
        if (!settings.HardwareAccelerationEnabled || settings.GraphicsAdapterId != "" || GraphicsOptions.EnvironmentOptions(settings) != null)
            throw new Exception("Graphics defaults");
        settings.GraphicsAdapterId = "missing-device";
        if (GraphicsOptions.EnvironmentOptions(settings) != null) throw new Exception("Missing GPU should use automatic selection");

        const string rendererScript = """
            (() => {
                const gl = document.createElement('canvas').getContext('webgl');
                const info = gl?.getExtension('WEBGL_debug_renderer_info');
                return info ? gl.getParameter(info.UNMASKED_RENDERER_WEBGL) : 'WebGL unavailable';
            })()
            """;
        Log($"PASS auto / WebView2 {home.Core.Environment.BrowserVersionString}: {await home.Core.ExecuteScriptAsync(rendererScript)}");
        async Task<string> Renderer() {
            settings.Save();
            var restored = Preferences.Read(directory);
            if (restored.GraphicsAdapterId != settings.GraphicsAdapterId || restored.HardwareAccelerationEnabled != settings.HardwareAccelerationEnabled)
                throw new Exception("Graphics preferences were not persisted");
            var testEnv = await CoreWebView2Environment.CreateWithOptionsAsync(null,
                Path.Combine(directory, Guid.NewGuid().ToString("N")), GraphicsOptions.EnvironmentOptions(restored));
            var controller = await testEnv.CreateCoreWebView2ControllerAsync(BrowserParent);
            try {
                controller.IsVisible = false;
                return await controller.CoreWebView2.ExecuteScriptAsync(rendererScript);
            } finally { controller.Close(); }
        }

        foreach (var adapter in adapters.Skip(1)) {
            settings.GraphicsAdapterId = adapter.Id;
            string renderer = await Renderer();
            if (!renderer.Contains(adapter.Name, StringComparison.OrdinalIgnoreCase) &&
                (adapter.DeviceId == 0 || !renderer.Contains($"0x{adapter.DeviceId:X8}", StringComparison.OrdinalIgnoreCase)))
                throw new Exception($"Selected {adapter.Name}, WebGL reported {renderer}");
            Log($"PASS selected {adapter.Name}: {renderer}");
        }
        settings.HardwareAccelerationEnabled = false;
        var software = await Renderer();
        if (!new[] { "Basic Render Driver", "SwiftShader", "WARP", "WebGL unavailable" }.Any(n => software.Contains(n, StringComparison.OrdinalIgnoreCase)))
            throw new Exception($"Hardware acceleration disabled, WebGL reported {software}");
        Log($"PASS hardware acceleration off: {software}");
        Log("COMPLETE"); Close();
    }
}
