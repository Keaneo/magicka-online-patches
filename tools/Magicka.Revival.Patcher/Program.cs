using System;

namespace Magicka.Revival.Patcher;

internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length != 3)
        {
            Console.Error.WriteLine("Usage: Magicka.Revival.Patcher <CommunityPatch-0.0.60-Magicka.exe> <net35-Revival.Runtime.dll> <new-output.exe>");
            Console.Error.WriteLine("Static preparation only; never installs or launches Magicka.");
            return 2;
        }
        try
        {
            PatchReport report = RevivalPatcher.PatchFiles(args[0], args[1], args[2]);
            Console.WriteLine("Prepared " + report.Hooks.Length + " multiplayer hooks. SHA-256: " + report.OutputSha256);
            Console.WriteLine("Experimental; Steam delivery and multiplayer gameplay await live testing.");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error.Message); return 1; }
    }
}
