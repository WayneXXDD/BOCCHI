using System;
using System.IO;

namespace BOCCHI.Modules.Carrots;

// Runs before GetPluginConfig/Migrate. It never rewrites the user's current settings.
public static class CarrotUpgradeBackup
{
    public static bool TryEnsure(string configurationFile, string configurationDirectory, Action<Exception> reportFailure)
    {
        try
        {
            Ensure(configurationFile, configurationDirectory);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            reportFailure(exception);
            return false;
        }
    }

    public static void Ensure(string configurationFile, string configurationDirectory)
    {
        if (!File.Exists(configurationFile)) return;
        var folder = Path.Combine(configurationDirectory, "backups", "wayne-carrot-3.6.3.1");
        Directory.CreateDirectory(folder);
        CopyOnce(configurationFile, Path.Combine(folder, "BOCCHI.json"));
        var cache = Path.Combine(configurationDirectory, "runtime-hunt-nodes", "carrot-1346.json");
        if (File.Exists(cache)) CopyOnce(cache, Path.Combine(folder, "carrot-1346.json"));
    }

    private static void CopyOnce(string source, string destination)
    {
        if (File.Exists(destination)) return;
        // Copy to a sibling then publish atomically, so an interrupted copy is never a valid backup.
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.Copy(source, temporary, false);
            if (!File.Exists(destination)) File.Move(temporary, destination, false);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
