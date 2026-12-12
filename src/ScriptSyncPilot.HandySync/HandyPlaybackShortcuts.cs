namespace ScriptSyncPilot.HandySync;

internal static class HandyPlaybackShortcuts
{
    public static bool TryHandle(Form view, HandySyncSessionController controller, ref Message message, Keys keys)
    {
        const int keyDown = 0x0100;
        const int character = 0x0102;
        if (message.Msg != keyDown && message.Msg != character) return false;
        Control? focused = view.ActiveControl;
        while (focused is ContainerControl container && container.ActiveControl is { } child) focused = child;
        if (focused is TextBoxBase or ComboBox || (keys & Keys.Modifiers) != Keys.None) return false;
        if (keys == Keys.Space && focused is DeviceSliderControl { IsRange: true }) return false;
        // Space is an input key on buttons, so also intercept its translated character.
        if (message.Msg == character) return keys == Keys.Space;
        if (keys == Keys.Space)
        {
            if ((message.LParam.ToInt64() & (1L << 30)) == 0 && controller.State.Current.CanTogglePlayback)
                _ = controller.ToggleVideoPausedAsync();
            return true;
        }
        if (focused is DeviceSliderControl) return false;
        var seconds = keys switch { Keys.Left => -5, Keys.Right => 5, Keys.Up => 60, Keys.Down => -60, _ => 0 };
        if (seconds == 0) return false;
        _ = controller.SeekVideoRelativeAsync(seconds);
        return true;
    }
}
