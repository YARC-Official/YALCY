using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using YALCY;

namespace YALCY.CLI;

class Program
{
    private static HeadlessHost? _host;
    private static readonly ManualResetEventSlim _shutdownEvent = new(false);

    static async Task<int> Main(string[] args)
    {
        if (args.Length > 0 && string.Equals(args[0], "--replay", StringComparison.OrdinalIgnoreCase))
        {
            if (args.Length < 2 || args.Length > 3 || (args.Length == 3 && (!int.TryParse(args[2], out var parsedPort) || parsedPort is < 1 or > 65535)))
            {
                Console.Error.WriteLine("Usage: YALCY-cli --replay <capture.yargcapture> [port]");
                return 2;
            }
            var port = args.Length == 3 ? int.Parse(args[2]) : 36107;
            Console.WriteLine($"Replaying to 127.0.0.1:{port}. The receiving instance may activate physical lights, strobes or fog; disconnect those devices when testing.");
            using var cancellation = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancellation.Cancel(); };
            try { Console.WriteLine($"Replayed {await YALCY.Diagnostics.UdpCapture.ReplayAsync(args[1], port, cancellation.Token)} packets."); return 0; }
            catch (OperationCanceledException) { return 130; }
            catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
        }
        YALCY.Diagnostics.AppLog.EchoToConsole = true;
        YALCY.Diagnostics.AppLog.Initialize();
        Console.WriteLine($"YALCY CLI v{GetVersion()}");
        Console.WriteLine("Headless lighting integration for YARG");
        Console.WriteLine();

        // Set up Ctrl+C and SIGTERM handling
        Console.CancelKeyPress += OnCancelKeyPress;
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;

        try
        {
            _host = new HeadlessHost();
            await _host.InitializeAsync();

            Console.WriteLine();
            Console.WriteLine("YALCY is running. Press Ctrl+C to exit.");
            Console.WriteLine();

            // Wait for shutdown signal
            _shutdownEvent.Wait();

            return 0;
        }
        catch (Exception ex)
        {
            YALCY.Diagnostics.AppLog.Write(YALCY.Diagnostics.LogLevel.Error, "Application", ex.ToString());
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 1;
        }
    }

    private static void OnCancelKeyPress(object? sender, ConsoleCancelEventArgs e)
    {
        e.Cancel = true; // Prevent immediate termination
        Console.WriteLine();
        Console.WriteLine("Received shutdown signal...");
        TriggerShutdown();
    }

    private static void OnProcessExit(object? sender, EventArgs e)
    {
        TriggerShutdown();
        YALCY.Diagnostics.AppLog.Shutdown();
    }

    private static void TriggerShutdown()
    {
        if (_host != null)
        {
            _host.ShutdownAsync().GetAwaiter().GetResult();
            _host = null;
        }
        _shutdownEvent.Set();
    }

    private static string GetVersion()
    {
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        if (version != null)
        {
            return $"{version.Major}.{version.Minor}.{version.Build}";
        }
        return "1.0.0";
    }
}
