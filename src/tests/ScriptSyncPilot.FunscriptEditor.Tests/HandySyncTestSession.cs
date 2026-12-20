using ScriptSyncPilot.Common;
using ScriptSyncPilot.HandySync;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

internal static class HandySyncTestSession
{
    // Playback fixtures explicitly model a selected, installed script before marking the device ready.
    public static void Ready(HandySyncSessionController controller)
    {
        if (controller.SelectedScript is null) controller.SelectScript(new Funscript(), "");
        controller.InstalledScriptClient = controller.Handy;
        controller.InstalledScriptVersion = controller.ScriptVersion;
        controller.CompleteDevicePreparation();
    }
}
