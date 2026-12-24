using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Scrova.Core;

/// <summary>
/// Manages the per-user HKCU Run key entry so the unpackaged Windows app can start
/// automatically at sign-in (quietly minimized to the system tray).
/// </summary>
public static class StartupRegistration
{
    public const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string ValueName = "Scrova";
    public const string MinimizedArgument = "--minimized";

    [SupportedOSPlatform("windows")]
    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(ValueName) is string value && !string.IsNullOrWhiteSpace(value);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            AppLog.Error("startup.read", ex);
            return false;
        }
    }

    [SupportedOSPlatform("windows")]
    public static void SetEnabled(bool enabled, string? executablePath = null)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true)
            ?? throw new InvalidOperationException($"Could not open HKCU\\{RunKeyPath}.");

        if (enabled)
        {
            var exe = executablePath ?? Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe))
            {
                throw new InvalidOperationException("Could not determine the Scrova executable path.");
            }

            key.SetValue(ValueName, FormatRunCommand(exe), RegistryValueKind.String);
        }
        else
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }

    public static string FormatRunCommand(string executablePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        return $"\"{executablePath.Trim().Trim('"')}\" {MinimizedArgument}";
    }

    public static bool HasMinimizedArgument(IEnumerable<string> args) =>
        args.Any(arg => string.Equals(arg, MinimizedArgument, StringComparison.OrdinalIgnoreCase));
}
