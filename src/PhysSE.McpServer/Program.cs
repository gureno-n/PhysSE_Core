using System;
using System.IO;
using System.Text;

namespace PhysSE.McpServer
{
    public static class Program
    {
        public static int Main(string[] args)
        {
            string? presetsDir = null;
            string? outputDir = null;
            string? allowedOutputRoot = null;
            bool allowDevPresetDiscovery = false;
            bool allowArbitraryPresetPaths = false;

            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if (arg == "--version" || arg == "-v")
                {
                    Console.WriteLine($"PhysSE.McpServer {McpStdioServer.GetServerVersion()}");
                    return 0;
                }
                if (arg == "--help" || arg == "-h")
                {
                    Console.WriteLine("Usage: PhysSE.McpServer [--stdio] [--presets-dir <path>] [--output-dir <path>] [--allowed-output-root <path>] [--allow-dev-preset-discovery] [--allow-arbitrary-preset-paths] [--version]");
                    return 0;
                }
                if (arg == "--presets-dir" && i + 1 < args.Length)
                {
                    presetsDir = args[++i];
                }
                else if (arg == "--output-dir" && i + 1 < args.Length)
                {
                    outputDir = args[++i];
                }
                else if (arg == "--allowed-output-root" && i + 1 < args.Length)
                {
                    allowedOutputRoot = args[++i];
                }
                else if (arg == "--allow-dev-preset-discovery")
                {
                    allowDevPresetDiscovery = true;
                }
                else if (arg == "--allow-arbitrary-preset-paths")
                {
                    allowArbitraryPresetPaths = true;
                }
            }

            var utf8NoBom = new UTF8Encoding(false);
            Console.InputEncoding = utf8NoBom;
            Console.OutputEncoding = utf8NoBom;

            using var stdinReader = new StreamReader(Console.OpenStandardInput(), utf8NoBom, detectEncodingFromByteOrderMarks: false, bufferSize: 65536, leaveOpen: true);
            using var stdoutWriter = new StreamWriter(Console.OpenStandardOutput(), utf8NoBom, bufferSize: 65536, leaveOpen: true) { NewLine = "\n" };

            var locator = new PresetLocator(presetsDir, allowDevPresetDiscovery, allowArbitraryPresetPaths);
            var handlers = new McpToolHandlers(locator, outputDir, allowedOutputRoot);
            var server = new McpStdioServer(handlers);

            server.Run(stdinReader, stdoutWriter, Console.Error);
            return 0;
        }
    }
}
