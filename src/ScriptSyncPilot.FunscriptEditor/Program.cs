using ScriptSyncPilot.Common;

namespace ScriptSyncPilot.FunscriptEditor;

public static class Program
{
    [STAThread]
    private static void Main()
    {
        AppLog.Init("ScriptSyncPilot.FunscriptEditor");
        AppLog.WriteStartupInformation();
        ApplicationConfiguration.Initialize();
        using var application = new EditorApplication();
        var session = application.CreateSession();
        Application.Run(new MainForm(EditorSettings.Load(), session));
    }
}
