using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Launchpad.Core;

namespace Launchpad.Services;

internal sealed class AppLauncher
{
    private static readonly HashSet<string> ElevatableExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".bat", ".cmd", ".msi", ".msc", ".ps1", ".com",
    };

    public static bool CanRunAsAdmin(LaunchableApp? app)
    {
        if (app is null || AppImportService.IsWebUrl(app.ParsingName)
            || app.ParsingName.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return File.Exists(app.ParsingName) && ElevatableExtensions.Contains(Path.GetExtension(app.ParsingName));
    }

    public static bool CanOpenLocation(LaunchableApp? app)
    {
        if (app is null || AppImportService.IsWebUrl(app.ParsingName)
            || app.ParsingName.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return File.Exists(app.ParsingName) || Directory.Exists(app.ParsingName);
    }

    public Task LaunchAsync(LaunchableApp app) => RunOnStaAsync(() => Launch(app, asAdmin: false));

    public Task LaunchAsAdminAsync(LaunchableApp app) => RunOnStaAsync(() => Launch(app, asAdmin: true));

    public void OpenLocation(LaunchableApp app)
    {
        if (File.Exists(app.ParsingName))
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{app.ParsingName}\"") { UseShellExecute = true });
            return;
        }

        if (Directory.Exists(app.ParsingName))
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{app.ParsingName}\"") { UseShellExecute = true });
            return;
        }

        throw new InvalidOperationException($"找不到“{app.Name}”的文件位置。");
    }

    private static Task RunOnStaAsync(Action action)
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                action();
                completion.TrySetResult(true);
            }
            catch (Exception exception)
            {
                completion.TrySetException(exception);
            }
        })
        {
            IsBackground = true,
            Name = "Launchpad application launch",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    private static void Launch(LaunchableApp app, bool asAdmin)
    {
        var parsingName = app.ParsingName;
        var isShellItem = parsingName.StartsWith("shell:", StringComparison.OrdinalIgnoreCase);
        var executeInfo = new NativeMethods.ShellExecuteInfo
        {
            Size = Marshal.SizeOf<NativeMethods.ShellExecuteInfo>(),
            Mask = 0x00000100u | 0x00000400u | (isShellItem ? 0x0000000Cu : 0u),
            Verb = asAdmin ? "runas" : "open",
            File = parsingName,
            Parameters = string.IsNullOrWhiteSpace(app.Arguments) ? null : app.Arguments,
            Directory = string.IsNullOrWhiteSpace(app.WorkingDirectory) ? null : app.WorkingDirectory,
            Show = 1,
        };

        if (!NativeMethods.ShellExecuteEx(ref executeInfo))
        {
            var code = Marshal.GetLastWin32Error();
            if (asAdmin && code == 1223) // ERROR_CANCELLED (user dismissed UAC prompt)
            {
                return;
            }

            throw new Win32Exception(code, $"无法打开“{app.Name}”。");
        }
    }
}
