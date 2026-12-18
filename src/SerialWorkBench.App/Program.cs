using System.Reflection;
using SerialWorkBench.Core.Mcp;

namespace SerialWorkBench.App;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Any(a => a.Equals("--mcp-bridge", StringComparison.OrdinalIgnoreCase)))
        {
            var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.1.0";
            return McpStdioBridge.RunStdioAsync(args, version).GetAwaiter().GetResult();
        }

        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
