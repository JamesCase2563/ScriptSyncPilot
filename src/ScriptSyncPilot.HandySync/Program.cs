using ScriptSyncPilot.Common;

namespace ScriptSyncPilot.HandySync;

public static class Program
{
    [STAThread]
    private static void Main()
    {
        AppLog.Init("ScriptSyncPilot.HandySync");
        AppLog.WriteStartupInformation();
        ApplicationConfiguration.Initialize();
        using var form = new MainForm();
        Application.Run(form);
    }
}
