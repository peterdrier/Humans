using Humans.Integration.Tests.Localization;

namespace Humans.ScreenHost;

internal static class EntryPoint
{
    // A file keeps persona ids out of URLs and gives Playwright the ephemeral loopback port.
    public static async Task Main(string[] args)
    {
        if (args.Length != 1)
            throw new ArgumentException("Supply a new path for the JSON fixture manifest.", nameof(args));

        var manifest = Path.GetFullPath(args[0]);
        // The MVC test host looks for MvcTestingAppManifest.json in the current directory.
        Directory.SetCurrentDirectory(AppContext.BaseDirectory);
        await using var demo = await ScreenDemo.StartAsync(manifest);
        Console.WriteLine("Ready. Press Enter to stop and discard the synthetic database.");
        Console.ReadLine();
    }
}
