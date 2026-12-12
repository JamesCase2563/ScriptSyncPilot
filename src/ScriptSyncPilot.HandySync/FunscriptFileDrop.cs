namespace ScriptSyncPilot.HandySync;

/// <summary>Translates a single script file drop into the existing open command.</summary>
internal static class FunscriptFileDrop
{
    public static void Attach(Control surface, Action<string> openScript, Func<bool> canOpen)
    {
        surface.AllowDrop = true;
        surface.DragEnter += SetEffect;
        surface.DragOver += SetEffect;
        surface.DragDrop += (_, e) =>
        {
            e.Effect = DragDropEffects.None;
            if (canOpen() && (e.AllowedEffect & DragDropEffects.Copy) != 0 && GetScriptPath(e.Data) is { } path)
            {
                openScript(path);
                e.Effect = DragDropEffects.Copy;
            }
        };
        foreach (Control child in surface.Controls)
            Attach(child, openScript, canOpen);
        surface.ControlAdded += (_, e) =>
        {
            if (e.Control is { } child) Attach(child, openScript, canOpen);
        };

        void SetEffect(object? sender, DragEventArgs e) =>
            e.Effect = canOpen() && (e.AllowedEffect & DragDropEffects.Copy) != 0 && GetScriptPath(e.Data) is not null
                ? DragDropEffects.Copy : DragDropEffects.None;
    }

    private static string? GetScriptPath(IDataObject? data)
    {
        if (data?.GetData(DataFormats.FileDrop) is not string[] { Length: 1 } paths)
            return null;
        var path = paths[0];
        if (!File.Exists(path)) return null;
        var extension = Path.GetExtension(path);
        return extension.Equals(".funscript", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".json", StringComparison.OrdinalIgnoreCase) ? path : null;
    }
}
