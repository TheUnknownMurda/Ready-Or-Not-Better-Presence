namespace RonPresence;

/// <summary>Journal texte à côté du programme, remis à zéro au démarrage quand il dépasse 1 Mo.</summary>
internal static class Log
{
    private static readonly Lock Writing = new();

    public static string FilePath { get; } = Path.Combine(AppContext.BaseDirectory, "ron-presence.log");

    static Log()
    {
        if (new FileInfo(FilePath) is { Exists: true, Length: > 1 << 20 } file)
            try { file.Delete(); } catch (IOException) { }
    }

    public static void Write(string message)
    {
        lock (Writing)
            try { File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {message}{Environment.NewLine}"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
