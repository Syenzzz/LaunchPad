using Microsoft.Win32;

namespace Launchpad.Services;

internal static class StartupRegistration
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "LaunchPad";

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            var existing = key?.GetValue(ValueName) as string;
            if (string.IsNullOrWhiteSpace(existing))
            {
                return false;
            }

            var currentPath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(currentPath))
            {
                return true;
            }

            var trimmed = existing.Trim().Trim('"');
            return string.Equals(trimmed, currentPath, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    public static string? SetEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath);
            if (key is null)
            {
                return "无法访问当前用户的启动注册表项。";
            }

            if (enabled)
            {
                var processPath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(processPath))
                {
                    return "无法确定当前程序路径。";
                }

                key.SetValue(ValueName, $"\"{processPath}\"", RegistryValueKind.String);
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }

            return null;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return $"更新开机自启动失败：{ex.Message}";
        }
    }
}
