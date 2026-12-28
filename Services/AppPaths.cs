using System;
using System.IO;
using Microsoft.Win32;

namespace TopLyric.Services;

public static class AppPaths
{
    public static string BaseDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TopLyric");
    public static string SettingsFile => Path.Combine(BaseDir, "settings.json");
    public static string LyricCacheDir => Path.Combine(BaseDir, "lyrics");
    public static string LogFile => Path.Combine(BaseDir, "logs", "toplyric.log");

    public static void Ensure()
    {
        Directory.CreateDirectory(BaseDir);
        Directory.CreateDirectory(LyricCacheDir);
        Directory.CreateDirectory(Path.GetDirectoryName(LogFile)!);
    }
}

public static class Log
{
    private static readonly object Gate = new();

    public static void Info(string msg) => Write("INFO", msg);
    public static void Warn(string msg) => Write("WARN", msg);
    public static void Error(string msg, Exception? ex = null) =>
        Write("ERR ", ex == null ? msg : $"{msg} :: {ex.GetType().Name}: {ex.Message}");

    private static void Write(string level, string msg)
    {
        try
        {
            lock (Gate)
            {
                var fi = new FileInfo(AppPaths.LogFile);
                if (fi.Exists && fi.Length > 2_000_000) fi.Delete();
                File.AppendAllText(AppPaths.LogFile, $"{DateTime.Now:HH:mm:ss.fff} {level} {msg}{Environment.NewLine}");
            }
        }
        catch
        {
            // 日志失败不影响主流程
        }
    }
}

/// <summary>HKCU Run 开机自启。</summary>
public static class AutoStart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "TopLyric";

    private static string ExePath => Environment.ProcessPath ?? "";

    public static bool IsEnabled()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey);
            return k?.GetValue(ValueName) is string;
        }
        catch { return false; }
    }

    public static void Set(bool on)
    {
        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(RunKey);
            if (on) k.SetValue(ValueName, $"\"{ExePath}\"");
            else k.DeleteValue(ValueName, false);
        }
        catch (Exception ex) { Log.Warn("设置开机自启失败: " + ex.Message); }
    }
}