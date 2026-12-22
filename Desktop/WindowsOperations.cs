using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace CoreShift.Desktop;

internal static class WindowsOperations
{
    private const int ReportLimit = 24_000;
    private const int PackageDataLimit = 1_000_000;
    private static readonly TimeSpan MaintenanceTimeout = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan PackageTimeout = TimeSpan.FromMinutes(2);
    internal sealed record Result(int ExitCode, string Output, string Error);
    internal enum PackageRemoval { Removed, AlreadyAbsent, NotRemovable }
    internal sealed record Package(string Name, string DisplayName, string FullName, string Family, string Version);

    private static readonly HashSet<string> OptionalApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft.MicrosoftSolitaireCollection", "Clipchamp.Clipchamp", "Microsoft.BingNews", "Microsoft.BingWeather",
        "Microsoft.WindowsMaps", "Microsoft.WindowsFeedbackHub", "Microsoft.MicrosoftStickyNotes", "Microsoft.GetHelp",
        "Microsoft.Getstarted", "Microsoft.People", "Microsoft.SkypeApp", "Microsoft.WindowsSoundRecorder",
        "Microsoft.WindowsAlarms", "Microsoft.OutlookForWindows", "Microsoft.PowerAutomateDesktop", "Microsoft.Todos",
        "Microsoft.ZuneMusic", "Microsoft.ZuneVideo", "Microsoft.YourPhone", "Microsoft.Windows.DevHome",
        "Microsoft.Microsoft3DViewer", "Microsoft.3DBuilder", "Microsoft.MSPaint", "Microsoft.Office.OneNote",
        "microsoft.windowscommunicationsapps", "Microsoft.Messaging", "Microsoft.MixedReality.Portal"
    };

    internal static bool CanRemove(Package app) => OptionalApps.Contains(app.Name);

    internal static async Task<Package[]> ReadPackagesAsync()
    {
        var result = await PowerShellAsync("""
            $appNames = @{}
            try {
                Get-StartApps | ForEach-Object {
                    if ($_.AppID -and $_.AppID.Contains('!') -and $_.Name) {
                        $family = $_.AppID.Split('!')[0]
                        if (-not $appNames.ContainsKey($family)) { $appNames[$family] = $_.Name }
                    }
                }
            } catch { }
            $packages = @(Get-AppxPackage -PackageTypeFilter Main | Where-Object {
                -not $_.IsFramework -and -not $_.IsResourcePackage -and -not $_.NonRemovable
            } | ForEach-Object {
                $displayName = $appNames[$_.PackageFamilyName]
                if (-not $displayName) { $displayName = $_.Name }
                [PSCustomObject]@{ Name = $_.Name; DisplayName = $displayName; FullName = $_.PackageFullName;
                    Family = $_.PackageFamilyName; Version = $_.Version.ToString() }
            })
            ConvertTo-Json -InputObject $packages -Compress
            """, PackageDataLimit);
        EnsureSuccess(result);
        return JsonSerializer.Deserialize<Package[]>(result.Output.Trim()) ?? [];
    }

    internal static async Task<PackageRemoval> RemovePackageAsync(Package package)
    {
        if (!CanRemove(package) || !package.FullName.StartsWith(package.Name + "_", StringComparison.OrdinalIgnoreCase) ||
            !package.FullName.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or '_'))
            throw new InvalidOperationException("This package is outside the supported removal list.");

        var result = await PowerShellAsync($$"""
            $package = Get-AppxPackage -Name '{{package.Name}}' | Where-Object { $_.PackageFullName -eq '{{package.FullName}}' }
            if (-not $package) { 'AlreadyAbsent'; return }
            if ($package.NonRemovable -or $package.IsFramework -or $package.IsResourcePackage) { 'NotRemovable'; return }
            Remove-AppxPackage -Package $package.PackageFullName | Out-Null
            if (Get-AppxPackage -Name '{{package.Name}}' | Where-Object { $_.PackageFullName -eq '{{package.FullName}}' }) {
                throw 'The package is still installed for the current user.'
            }
            'Removed'
            """);
        EnsureSuccess(result);
        return result.Output.Trim() switch
        {
            "Removed" => PackageRemoval.Removed,
            "AlreadyAbsent" => PackageRemoval.AlreadyAbsent,
            "NotRemovable" => PackageRemoval.NotRemovable,
            _ => throw new InvalidOperationException("Windows did not return a recognized removal result.")
        };
    }

    internal static Task<Result> CreateRestorePointAsync() => PowerShellAsync("""
        $existing = @(Get-ComputerRestorePoint | ForEach-Object SequenceNumber)
        Checkpoint-Computer -Description 'CoreShift' -RestorePointType 'MODIFY_SETTINGS'
        $created = Get-ComputerRestorePoint | Where-Object { $_.SequenceNumber -notin $existing } | Select-Object -First 1
        if (-not $created) { throw 'Windows did not create a new restore point. Check System Protection and recent restore points.' }
        $created | Format-List Description, SequenceNumber, CreationTime | Out-String
        """);

    private static Task<Result> PowerShellAsync(string script, int outputLimit = ReportLimit)
    {
        const string prologue = "$ErrorActionPreference='Stop'; [Console]::OutputEncoding=[Text.UTF8Encoding]::new($false); try {\n";
        const string epilogue = "\n} catch { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }";
        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(prologue + script + epilogue));
        return RunAsync(Path.Combine("WindowsPowerShell", "v1.0", "powershell.exe"),
            ["-NoProfile", "-NonInteractive", "-EncodedCommand", encoded], Encoding.UTF8, PackageTimeout, outputLimit);
    }

    private static void EnsureSuccess(Result result)
    {
        if (result.ExitCode != 0)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(result.Error) ? result.Output.Trim() : result.Error.Trim());
    }

    internal static async Task<Result> RunAsync(string executable, string[] arguments, Encoding? encoding = null,
        TimeSpan? timeout = null, int outputLimit = ReportLimit)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, executable))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = encoding,
            StandardErrorEncoding = encoding
        };
        foreach (string argument in arguments)
            start.ArgumentList.Add(argument);

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Windows did not start the requested tool.");
        TimeSpan limit = timeout ?? (executable == "powercfg.exe" ? PackageTimeout : MaintenanceTimeout);
        using var deadline = new CancellationTokenSource(limit);
        var token = deadline.Token;
        var output = ReadBoundedAsync(process.StandardOutput, outputLimit, token);
        var error = ReadBoundedAsync(process.StandardError, ReportLimit, token);
        try
        {
            await Task.WhenAll(process.WaitForExitAsync(token), output, error).WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException)
            {
                Debug.WriteLine(ex);
            }
            throw new InvalidOperationException(SmartResourceDispatcher.Core.UiText.Get("Системная операция превысила время ожидания."));
        }
        if (outputLimit == PackageDataLimit && output.Result.Truncated)
            throw new InvalidDataException("Windows returned too much package data.");
        return new Result(process.ExitCode, output.Result.Text, error.Result.Text);
    }

    private static async Task<(string Text, bool Truncated)> ReadBoundedAsync(StreamReader reader, int limit, CancellationToken token)
    {
        var buffer = new char[4096];
        var captured = new StringBuilder();
        bool truncated = false;
        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) > 0)
        {
            int remaining = limit - captured.Length;
            captured.Append(buffer, 0, Math.Min(read, remaining));
            truncated |= read > remaining;
        }
        if (truncated)
            captured[limit - 1] = '…';
        return (captured.ToString(), truncated);
    }
}
