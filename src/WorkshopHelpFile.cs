using System.Text.Json;

namespace EquinoxCompanion;

internal static class WorkshopHelpFile
{
    internal static T? Read<T>(string path) where T : class =>
        Update<T>(path, static current => current);

    // The data file is replaced on commit. Keep a stable sibling lock across
    // the whole read/edit/replace and let the caller retry contention later.
    internal static T? Update<T>(string path, Func<T?, T?> edit) where T : class
    {
        try
        {
            path = Path.GetFullPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var guard = new FileStream(path + ".lock", FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
            var current = Load<T>(path);
            var next = edit(current);
            if (ReferenceEquals(current, next)) return current;
            if (next == null) throw new InvalidOperationException("Cannot replace the workshop plan with null.");
            AtomicConfigurationFile.Write(path, stream => JsonSerializer.Serialize(stream, next));
            return next;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            System.Security.SecurityException or JsonException or NotSupportedException or ArgumentException)
        {
            throw new InvalidOperationException("Could not open or save the shared workshop plan. Check the file and other clients.", error);
        }
    }

    private static T? Load<T>(string path) where T : class
    {
        FileStream stream;
        try { stream = File.OpenRead(path); }
        catch (FileNotFoundException) { return null; }
        using (stream)
            return JsonSerializer.Deserialize<T>(stream) ?? throw new JsonException("Empty workshop plan.");
    }
}
