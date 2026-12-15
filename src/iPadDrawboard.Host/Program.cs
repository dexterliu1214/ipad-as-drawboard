using iPadDrawboard.Host.Models;
using iPadDrawboard.Host.Native;
using iPadDrawboard.Host.Server;
using iPadDrawboard.Host.UI;
using WinFormsApp = System.Windows.Forms.Application;

namespace iPadDrawboard.Host;

internal static class Program
{
    private const int DefaultPort = 8765;

    [STAThread]
    private static void Main(string[] args)
    {
        int port = ParsePort(args, DefaultPort);

        WinFormsApp.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        WinFormsApp.EnableVisualStyles();
        WinFormsApp.SetCompatibleTextRenderingDefault(false);

        var config = new TabletConfig();
        using var penInjector = new SyntheticPenInjector(config);
        var keyboard = new Win32Keyboard();
        using var streamService = new ScreenStreamService(config);
        var server = new TabletWebServer(config, penInjector, keyboard, streamService, port);

        try
        {
            server.StartAsync().GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"無法啟動本地伺服器 (Port {port})：\n{ex.Message}\n\n請確認 Port {port} 未被其他程式佔用，或改用 --port <埠號> 啟動。",
                "iPad Drawboard Host 啟動失敗",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            return;
        }

        try
        {
            using var form = new MainForm(config, penInjector, server, streamService);
            WinFormsApp.Run(form);
        }
        finally
        {
            keyboard.ReleaseAllHeldKeys();
            penInjector.ResetState();
            server.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    private static int ParsePort(string[] args, int fallback)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] is "--port" or "-p" && int.TryParse(args[i + 1], out int parsed) && parsed is > 0 and <= 65535)
            {
                return parsed;
            }
        }
        return fallback;
    }
}
