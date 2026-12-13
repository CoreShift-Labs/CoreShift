using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using SmartResourceDispatcher.Core;

namespace CoreShift.Desktop;

public partial class MainWindow
{
    private Task<bool> ChangeTweakWithPrivilegesAsync(WindowsTweak tweak, bool restore) =>
        tweak.Hive == RegistryHive.CurrentUser || AdministratorOperation.IsAdministrator
            ? RunInBackground(() => TweaksEngine.Change(tweak, restore))
            : TrackOperation(AdministratorOperation.ChangeAsync("tweak", tweak.Id,
                tweak.AppliedValue.ToString(CultureInfo.InvariantCulture), restore ? "restore" : "apply"));

    private Task<bool> ChangePagefileWithPrivilegesAsync(uint initial, uint maximum, bool restore, string? expectedPath) =>
        AdministratorOperation.IsAdministrator
            ? RunInBackground(() => PagefileIncrease.Change(initial, maximum, restore, expectedPath))
            : TrackOperation(AdministratorOperation.ChangeAsync("pagefile", initial.ToString(CultureInfo.InvariantCulture),
                maximum.ToString(CultureInfo.InvariantCulture), restore ? "restore" : "apply", expectedPath ?? ""));

    private Task<bool> ChangeIndexWithPrivilegesAsync(string folder, bool restore) =>
        AdministratorOperation.IsAdministrator
            ? RunInBackground(() => SearchIndexExclusions.Change(folder, restore))
            : TrackOperation(AdministratorOperation.ChangeAsync("index", folder, restore ? "restore" : "apply"));

    private Task<WindowsOperations.Result> RunMaintenanceWithPrivilegesAsync(string tool) =>
        tool == "power-states" || AdministratorOperation.IsAdministrator
            ? AdministratorOperation.RunMaintenanceAsync(tool)
            : AdministratorOperation.RunElevatedMaintenanceAsync(tool);

    private async Task<bool> RestorePowerWithPrivilegesAsync(Guid expected)
    {
        try { return await RunInBackground(() => GamePowerProfile.RestoreInterruptedPlan(expected)); }
        catch (Win32Exception ex) when (ex.NativeErrorCode is 5 or 1314 && !AdministratorOperation.IsAdministrator)
        {
            using var identity = WindowsIdentity.GetCurrent();
            return await TrackOperation(AdministratorOperation.ChangeAsync("power-recovery",
                expected.ToString("D"), identity.User!.Value));
        }
    }

    internal static WindowsTweak? FindProtectionTweak(string id) =>
        ProtectionChoices.Select(choice => choice.Tweak).FirstOrDefault(tweak => tweak.Id == id);
}

// The elevated process dispatches one fixed operation and exits. No registry
// paths, executable names, scripts or result files are accepted from callers.
internal static class AdministratorOperation
{
    internal const string Argument = "--administrator-operation";
    private const string PipePrefix = "CoreShift.Admin.";
    private const int TransferTimeoutMilliseconds = 3000;
    private sealed record Reply(bool Changed, WindowsOperations.Result? Result, string? Error);

    internal static bool IsAdministrator
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    internal static async Task<bool> ChangeAsync(params string[] args) =>
        (await InvokeAsync(args).ConfigureAwait(false)).Changed;

    internal static async Task<WindowsOperations.Result> RunElevatedMaintenanceAsync(string tool) =>
        (await InvokeAsync(["maintenance", tool]).ConfigureAwait(false)).Result
            ?? throw new InvalidOperationException(UiText.Get("Операция с правами администратора завершилась без отчёта."));

    private static async Task<Reply> InvokeAsync(string[] args)
    {
        if (Environment.ProcessPath is not { } executable)
            throw new InvalidOperationException(UiText.Get("Не удалось запустить операцию с правами администратора."));

        string name = PipePrefix + Guid.NewGuid().ToString("N");
        using var identity = WindowsIdentity.GetCurrent();
        var security = new PipeSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new PipeAccessRule(identity.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.WriteData | PipeAccessRights.Synchronize, AccessControlType.Allow));
        using var pipe = NamedPipeServerStreamAcl.Create(name, PipeDirection.In, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 32768, 0, security);

        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = true,
            Verb = "runas",
            WorkingDirectory = Environment.SystemDirectory
        };
        if (string.Equals(Path.GetFileName(executable), "dotnet.exe", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(App).Assembly.Location);
        start.ArgumentList.Add(Argument);
        start.ArgumentList.Add(name);
        start.ArgumentList.Add(UiText.IsEnglish ? "en" : "ru");
        foreach (var arg in args)
            start.ArgumentList.Add(arg);

        Process? elevated;
        try { elevated = await Task.Run(() => Process.Start(start)).ConfigureAwait(false); }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            throw new InvalidOperationException(UiText.Get("Повышение прав отменено. Изменение не выполнено."), ex);
        }
        using var process = elevated ?? throw new InvalidOperationException(UiText.Get("Не удалось запустить операцию с правами администратора."));
        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(32));
        var receive = ReadReplyAsync(pipe, (uint)process.Id, stop.Token);
        try { await process.WaitForExitAsync(stop.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            try { await receive.ConfigureAwait(false); }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or JsonException) { Debug.WriteLine(ex); }
            throw new InvalidOperationException(UiText.Get("Системная операция превысила время ожидания."));
        }
        stop.CancelAfter(TransferTimeoutMilliseconds);
        Reply? reply;
        try { reply = await receive.ConfigureAwait(false); }
        catch (OperationCanceledException) { reply = null; }
        catch (JsonException ex) { throw new InvalidDataException(UiText.Get("Операция с правами администратора завершилась без отчёта."), ex); }
        if (reply?.Error is { } error)
            throw new InvalidOperationException(error);
        if (process.ExitCode != 0 || reply is null)
            throw new InvalidOperationException(UiText.Get("Операция с правами администратора завершилась без отчёта."));
        return reply;
    }

    private static async Task<Reply?> ReadReplyAsync(NamedPipeServerStream pipe, uint expectedPid, CancellationToken token)
    {
        while (true)
        {
            await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
            if (GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint pid) && pid == expectedPid)
                return await JsonSerializer.DeserializeAsync<Reply>(pipe, cancellationToken: token).ConfigureAwait(false);
            pipe.Disconnect();
        }
    }

    internal static async Task<int> ExecuteAsync(string[] args)
    {
        if (!IsAdministrator || args.Length < 4 || args[0] != Argument ||
            !args[1].StartsWith(PipePrefix, StringComparison.Ordinal) ||
            !Guid.TryParseExact(args[1].AsSpan(PipePrefix.Length), "N", out _) || args[2] is not ("ru" or "en"))
            return 1;

        UiText.IsEnglish = args[2] == "en";
        try
        {
            using var pipe = new NamedPipeClientStream(".", args[1], PipeAccessRights.WriteData | PipeAccessRights.Synchronize, PipeOptions.Asynchronous,
                TokenImpersonationLevel.Identification, HandleInheritability.None);
            // Open the channel before any changes; no orphaned operation if the originating app has gone away.
            await pipe.ConnectAsync(TransferTimeoutMilliseconds).ConfigureAwait(false);
            Reply reply;
            try { reply = await DispatchAsync(args[3..]).ConfigureAwait(false); }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
                reply = new Reply(false, null, ex.Message);
            }
            await JsonSerializer.SerializeAsync(pipe, reply).ConfigureAwait(false);
            await pipe.FlushAsync().ConfigureAwait(false);
            return reply.Error is null ? 0 : 1;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
        {
            Debug.WriteLine(ex);
            return 1;
        }
    }

    private static async Task<Reply> DispatchAsync(string[] args)
    {
        switch (args)
        {
            case ["tweak", var id, var requested, "apply" or "restore"]:
                var tweak = TweaksEngine.Catalog.Append(TweaksEngine.BackgroundDownloadLimit)
                    .FirstOrDefault(t => t.Id == id) ?? MainWindow.FindProtectionTweak(id);
                if (tweak is null || tweak.Hive != RegistryHive.LocalMachine ||
                    !int.TryParse(requested, NumberStyles.None, CultureInfo.InvariantCulture, out int value) ||
                    (tweak.Configurable ? value < tweak.MinimumValue || value > tweak.MaximumValue : value != tweak.AppliedValue))
                    break;
                return new Reply(TweaksEngine.Change(tweak with { AppliedValue = value }, args[3] == "restore"), null, null);
            case ["pagefile", var first, var last, "apply" or "restore", var path]:
                if (!uint.TryParse(first, NumberStyles.None, CultureInfo.InvariantCulture, out uint initial) ||
                    !uint.TryParse(last, NumberStyles.None, CultureInfo.InvariantCulture, out uint maximum))
                    break;
                return new Reply(PagefileIncrease.Change(initial, maximum, args[3] == "restore", path), null, null);
            case ["index", var folder, "apply" or "restore"]:
                return new Reply(SearchIndexExclusions.Change(folder, args[2] == "restore"), null, null);
            case ["power-recovery", var original, var callerSid]:
                using (var identity = WindowsIdentity.GetCurrent())
                {
                    if (identity.User?.Value != callerSid)
                        throw new InvalidOperationException(UiText.Get("Для восстановления плана питания нужны права того же пользователя Windows."));
                    if (!Guid.TryParseExact(original, "D", out var expected))
                        break;
                    return new Reply(GamePowerProfile.RestoreInterruptedPlan(expected), null, null);
                }
            case ["maintenance", var tool] when tool != "power-states":
                return new Reply(false, await RunMaintenanceAsync(tool).ConfigureAwait(false), null);
        }
        throw new ArgumentException(UiText.Get("Не удалось запустить операцию с правами администратора."));
    }

    internal static Task<WindowsOperations.Result> RunMaintenanceAsync(string tool) => tool switch
    {
        "sfc-check" => WindowsOperations.RunAsync("sfc.exe", ["/verifyonly"], Encoding.Unicode),
        "sfc" => WindowsOperations.RunAsync("sfc.exe", ["/scannow"], Encoding.Unicode),
        "dism" => WindowsOperations.RunAsync("dism.exe", ["/Online", "/Cleanup-Image", "/RestoreHealth"]),
        "dism-scan" => WindowsOperations.RunAsync("dism.exe", ["/Online", "/Cleanup-Image", "/ScanHealth"]),
        "analyze" => WindowsOperations.RunAsync("dism.exe", ["/Online", "/Cleanup-Image", "/AnalyzeComponentStore"]),
        "cleanup" => WindowsOperations.RunAsync("dism.exe", ["/Online", "/Cleanup-Image", "/StartComponentCleanup"]),
        "directplay" => WindowsOperations.RunAsync("dism.exe", ["/Online", "/Enable-Feature", "/FeatureName:DirectPlay", "/All", "/NoRestart"]),
        "netfx3" => WindowsOperations.RunAsync("dism.exe", ["/Online", "/Enable-Feature", "/FeatureName:NetFx3", "/All", "/NoRestart"]),
        "restore-point" => WindowsOperations.CreateRestorePointAsync(),
        "power-states" => WindowsOperations.RunAsync("powercfg.exe", ["/availableSleepStates"]),
        "hibernate-on" => WindowsOperations.RunAsync("powercfg.exe", ["/hibernate", "on"]),
        "hibernate-off" => WindowsOperations.RunAsync("powercfg.exe", ["/hibernate", "off"]),
        _ => throw new ArgumentException(nameof(tool))
    };

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint clientPid);
}
