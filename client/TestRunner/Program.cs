using SpaceInvadersClient.Tests;

try
{
    if (!args.Contains("--integration-only"))
    {
        SelfTests.Run();
        Console.WriteLine("OK: framing, commands, input, session transitions.");
        if (!args.Contains("--no-network"))
        {
            await SocketTests.RunAsync();
            Console.WriteLine("OK: loopback TCP, ordered send, fragmented/merged receive, disconnect.");
        }
    }
    int serverArg = Array.IndexOf(args, "--server");
    if (serverArg >= 0)
    {
        if (serverArg + 1 >= args.Length) throw new ArgumentException("Expected path after --server.");
        await ServerIntegration.RunAsync(args[serverArg + 1]);
        Console.WriteLine("OK: C# client against C++ server.");
    }
    else if (args.Contains("--integration-only"))
        throw new ArgumentException("--integration-only requires --server <path>.");
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex);
    Environment.ExitCode = 1;
}
