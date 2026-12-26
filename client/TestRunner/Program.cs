using SpaceInvadersClient.Tests;

try
{
    if (args.Length != 0 && args[0] == "--integration")
    {
        if (args.Length is < 4 or > 5 || !int.TryParse(args[2],out int port) || port is < 1 or > 65535)
            throw new ArgumentException("Usage: --integration host port tlsName [trustedCertificatePath]");
        await ServerIntegration.RunAsync(args[1],port,args[3],args.Length == 5 ? args[4] : null);
    }
    else
    {
        SelfTests.Run();
        Console.WriteLine("OK: NDJSON, commands v2, auth, chat, rooms, spectator, achievements, UDP state machine, MAC.");
        await SocketTests.RunAsync();
        Console.WriteLine("OK: TLS, certificate/name rejection, fragmented receive, ordered send.");
        await UdpSocketTests.RunAsync();
        Console.WriteLine("OK: loopback encrypted UDP bind and state.");
    }
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex.Message);
    Environment.ExitCode = 1;
}
