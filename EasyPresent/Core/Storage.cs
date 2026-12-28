using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace EasyPresent.Core;

/// <summary>
/// Saves everything as small JSON files in %AppData%\EasyPresent.
/// Writes go to a temp file first and the previous version is kept as .bak,
/// so a power cut while saving can never wipe the songbook.
/// </summary>
public static class Storage
{
    public static readonly string Folder =
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "EasyPresent");

    /// <summary>
    /// The app used to be called StageLight. On the first run of EasyPresent, copy the old songs,
    /// libraries and settings across so nothing has to be added again. The old folder is left untouched.
    /// </summary>
    public static void MigrateOldData()
    {
        try
        {
            if (Directory.Exists(Folder)) return;
            var old = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StageLight");
            if (!Directory.Exists(old)) return;
            Directory.CreateDirectory(Folder);
            foreach (var file in Directory.GetFiles(old))
            {
                var name = System.IO.Path.GetFileName(file);
                if (name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) continue;
                File.Copy(file, System.IO.Path.Combine(Folder, name), overwrite: false);
            }
        }
        catch
        {
            // Migration is a convenience only: a failure just means the app starts empty.
        }
    }

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // keep Yoruba / accented text readable in the file
    };

    public static string PathOf(string name) => System.IO.Path.Combine(Folder, name);

    public static bool Exists(string name) => File.Exists(PathOf(name)) || File.Exists(PathOf(name) + ".bak");

    public static T Load<T>(string name) where T : class, new()
    {
        var path = PathOf(name);
        foreach (var candidate in new[] { path, path + ".bak" })
        {
            try
            {
                if (!File.Exists(candidate)) continue;
                var json = File.ReadAllText(candidate);
                var value = JsonSerializer.Deserialize<T>(json, Options);
                if (value != null) return value;
            }
            catch
            {
                // Corrupt file: fall through to the backup copy.
            }
        }
        return new T();
    }

    public static void Save<T>(string name, T data)
    {
        Directory.CreateDirectory(Folder);
        var path = PathOf(name);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(data, Options));
        if (File.Exists(path))
            File.Replace(tmp, path, path + ".bak", ignoreMetadataErrors: true);
        else
            File.Move(tmp, path);
    }

    /// <summary>Writes a file the person chose the place of (a copy of the songbook).</summary>
    public static void WriteFile<T>(string path, T data) => File.WriteAllText(path, JsonSerializer.Serialize(data, Options));

    /// <summary>Reads such a file. Throws when it is something else.</summary>
    public static T ReadFile<T>(string path) where T : class => JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options)
        ?? throw new InvalidDataException("The file is empty.");

    public static void Log(string message)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var log = new FileInfo(PathOf("errors.log"));
            if (log.Exists && log.Length > 1_000_000) File.Move(log.FullName, PathOf("errors.old.log"), true); // never grows without end
            File.AppendAllText(PathOf("errors.log"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
        }
        catch
        {
            // Logging must never crash the app.
        }
    }
}
