using System.Text;
using Demo.Client;

Console.OutputEncoding = Encoding.UTF8;

var scenario = "menu";
var autoYes = false;
var endpoint = "http://localhost:5200/mcp";

for (var index = 0; index < args.Length; index++)
{
    switch (args[index])
    {
        case "--scenario" when index + 1 < args.Length:
            scenario = args[++index];
            break;
        case "--yes":
            autoYes = true;
            break;
        case "--mcp" when index + 1 < args.Length:
            endpoint = args[++index];
            break;
        case "--help":
        case "-h":
            ScenarioRunner.PrintHelp();
            return;
        default:
            Console.Error.WriteLine($"Unknown argument '{args[index]}'.");
            ScenarioRunner.PrintHelp();
            Environment.ExitCode = 2;
            return;
    }
}

await using var session = new DemoMcpSession(endpoint);
var runner = new ScenarioRunner(session);
try
{
    Environment.ExitCode = await runner.RunAsync(scenario, autoYes);
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex.Message);
    Environment.ExitCode = 1;
}
