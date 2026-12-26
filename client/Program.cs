using SpaceInvadersClient.UI;

namespace SpaceInvadersClient;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        if (args.Contains("--self-test"))
        {
            Tests.SelfTests.Run();
            MessageBox.Show("Проверки пройдены.");
            return;
        }
        Application.Run(new MainForm());
    }
}
