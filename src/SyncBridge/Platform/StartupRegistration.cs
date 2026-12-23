using Microsoft.Win32;

namespace SyncBridge.Platform;

/// <summary>"Start with Windows": a per-user Run entry that opens SyncBridge in the tray.</summary>
public static class StartupRegistration
{
    const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Name = "SyncBridge";

    public static void Apply(bool enabled)
    {
        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(Key, writable: true);
            if (enabled) k.SetValue(Name, $"\"{Environment.ProcessPath}\" --tray");
            else if (k.GetValue(Name) != null) k.DeleteValue(Name);
        }
        catch { /* blocked by policy; the setting simply won't take effect */ }
    }
}
