using System;
using System.IO;
using System.Text;
using Newtonsoft.Json;

namespace YALCY.Diagnostics;

/// <summary>Same-directory atomic replacement with a recoverable previous valid JSON file.</summary>
internal static class AtomicSettingsFile
{
    private static readonly object Gate = new();
    public static void Write<T>(string path, T value) where T : class
    {
        var json = JsonConvert.SerializeObject(value, Formatting.Indented);
        lock (Gate)
        {
            path = Path.GetFullPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    var bytes = Encoding.UTF8.GetBytes(json);
                    stream.Write(bytes);
                    stream.Flush(flushToDisk: true);
                }
                if (File.Exists(path))
                {
                    // Never replace a valid backup with a known-corrupt primary.
                    bool valid;
                    try { valid = Read<T>(path) is not null; }
                    catch (JsonException) { valid = false; }
                    if (valid) File.Replace(temporary, path, path + ".bak");
                    else File.Move(temporary, path, overwrite: true);
                }
                else File.Move(temporary, path);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }
    public static T Read<T>(string path) where T : class => JsonConvert.DeserializeObject<T>(File.ReadAllText(path))
        ?? throw new JsonSerializationException("Settings must contain a non-null object.");
}
