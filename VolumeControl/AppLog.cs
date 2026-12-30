using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace VolumeControl
{
    /// <summary>
    /// Простой потокобезопасный файл-лог. Пишет в %LOCALAPPDATA%\SimpleVolumeControl\log.txt
    /// с ротацией: при превышении ~512 КБ старый лог переименовывается в log.old.txt.
    /// </summary>
    internal static class AppLog
    {
        private const long MaxBytes = 512 * 1024;
        private static readonly object Sync = new();
        private static readonly string LogPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SimpleVolumeControl", "log.txt");

        public static void Info(string message) => Write("INFO ", message);

        public static void Error(string message, Exception ex = null)
        {
            var text = ex == null ? message : $"{message}: {ex.GetType().Name}: {ex.Message}";
            Write("ERROR", text);
            if (ex != null)
                Write("ERROR", ex.StackTrace ?? "(no stack trace)");
        }

        private static void Write(string level, string message)
        {
            try
            {
                lock (Sync)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(LogPath));

                    // Ротация: не даём логу расти бесконечно
                    var fi = new FileInfo(LogPath);
                    if (fi.Exists && fi.Length > MaxBytes)
                    {
                        try
                        {
                            File.Replace(LogPath, LogPath + ".old", null, true);
                        }
                        catch (IOException)
                        {
                            // На FAT-носителях Replace может не работать — просто перезаписываем
                            File.WriteAllText(LogPath, string.Empty);
                        }
                    }

                    File.AppendAllText(LogPath,
                        $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] [T{Thread.CurrentThread.ManagedThreadId:D2}] {message}{Environment.NewLine}");
                }
            }
            catch
            {
                // Лог не должен ронять приложение; в отладку хотя бы видно
                Debug.WriteLine(message);
            }
        }
    }
}
