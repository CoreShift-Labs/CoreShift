using System.Diagnostics;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;
using SmartResourceDispatcher.Core;

if (args is ["--idle"])
{
    Console.ReadLine();
    return;
}

if (args is ["--cleanup-selection"])
{
    CheckTempCleanup();
    return;
}

if (args is ["--cache-preview"])
{
    CheckExplorerCache();
    CheckDirectXCache();
    CheckNvidiaCaches();
    CheckWindowsReports();
    CheckFontCache();
    return;
}

if (args is ["--diagnosis-comparison"])
{
    QuickDiagnosisComparisonChecks.Run();
    FrameTimingCsvChecks.Run();
    return;
}

if (args is ["--assistant"])
{
    CheckAssistantGpuOverclock();
    return;
}

if (args is ["--performance"])
{
    CheckTweakRestore();
    CheckPagefileIncrease();
    CheckContextProfile();
    CheckContextProfileStopsOnSelectedExit();
    CheckFocusProfilePhases();
    CheckFocusProcessGroup();
    CheckFocusMeasurements();
    return;
}

if (args is ["--memory-knowledge"])
{
    CheckMemoryKnowledge();
    return;
}

CheckTempCleanup();
CheckTempDeleteAccess();
CheckExplorerCache();
CheckDirectXCache();
CheckNvidiaCaches();
CheckWindowsReports();
CheckFontCache();
CheckTweakRestore();
CheckPagefileIncrease();
CheckLoadTimeline();
CheckFocusSelection();
Console.WriteLine("PASS overview timeline, missing data, thresholds and saved application selection");
CheckPagefileAdvice();
CheckContextProfile();
CheckContextProfileStopsOnSelectedExit();
CheckFocusProfilePhases();
CheckFocusProcessGroup();
CheckFocusMeasurements();
CheckProcessMemoryTrim();
CheckAssistantGpuOverclock();
CheckMemoryKnowledge();
FrameTimingCsvChecks.Run();
GamePowerRecoveryChecks.Run();
QuickDiagnosisComparisonChecks.Run();

static void CheckAssistantGpuOverclock()
{
    Require(GpuOverclockAdvice.IsRequested("Можно начать разгон GPU прямо сейчас?"), "GPU overclock question bypasses the policy.");
    Require(GpuOverclockAdvice.IsRequested("Can I increase the graphics card power limit?"), "English GPU power-limit question bypasses the policy.");
    Require(GpuOverclockAdvice.IsRequested("А если 84 градуса?", followsGpuQuestion: true), "GPU follow-up bypasses the policy.");
    Require(GpuOverclockAdvice.IsRequested("А если 84?", followsGpuQuestion: true) &&
            GpuOverclockAdvice.ReportedCoreTemperature("А если 84?", followsGpuQuestion: true) == 84,
        "A numeric answer to the GPU temperature question should be interpreted in Celsius.");
    Require(GpuOverclockAdvice.ReportedCoreTemperature("84") is null, "A bare number outside GPU context was treated as temperature.");
    Require(GpuOverclockAdvice.IsRequested("Теперь можно?", followsGpuQuestion: true), "GPU approval follow-up bypasses the policy.");
    Require(!GpuOverclockAdvice.IsRequested("При CPU 84 °C можно разогнать процессор?", followsGpuQuestion: true), "CPU question used the GPU policy.");
    Require(!GpuOverclockAdvice.IsRequested("Что такое разгон GPU?"), "General explanation was routed as a request to overclock.");
    Require(GpuOverclockAdvice.ReportedCoreTemperature("Можно разогнать GPU при 84 °C?") == 84, "GPU core threshold was missed.");
    Require(GpuOverclockAdvice.ReportedCoreTemperature("CPU 84 °C, GPU 79,5 °C") == 79.5f, "CPU temperature was used for GPU.");
    Require(GpuOverclockAdvice.ReportedCoreTemperature("GPU hotspot 95 °C") is null, "Hotspot was treated as GPU core.");
    Require(GpuOverclockAdvice.ReportedCoreTemperature("GPU hotspot 95 °C, GPU Core 83 °C") == 83, "GPU core was not selected.");
    Require(GpuOverclockAdvice.ReportedCoreTemperature("Есть данные только о нагрузке GPU 95%") is null, "GPU load was treated as temperature.");
    Require(GpuOverclockAdvice.Reply(83, null).StartsWith("Температура ядра GPU 83 °C ниже", StringComparison.Ordinal), "83 °C should be below the threshold.");
    foreach (float temperature in new[] { 84f, 85f })
        Require(GpuOverclockAdvice.Reply(temperature, 40).StartsWith("Отложите разгон GPU", StringComparison.Ordinal), $"{temperature} °C should block overclocking.");
    Require(GpuOverclockAdvice.Reply(null, 84).StartsWith("Отложите разгон GPU", StringComparison.Ordinal), "A sensor reading at the threshold should block overclocking.");
    Require(GpuOverclockAdvice.Reply(null, null).StartsWith("Для оценки разгона нужен актуальный замер", StringComparison.Ordinal), "Missing GPU temperature should request a measurement.");
    Console.WriteLine("PASS deterministic GPU overclock advice");
}

static void CheckMemoryKnowledge()
{
    Require(MemoryKnowledge.Cards.Select(card => card.Id).Distinct(StringComparer.Ordinal).Count() == MemoryKnowledge.Cards.Count,
        "Memory guidance IDs must be unique");
    Require(MemoryKnowledge.Cards.All(card => card.Topics.Length > 0 && !string.IsNullOrWhiteSpace(card.Ru) &&
        !string.IsNullOrWhiteSpace(card.En) && card.Sources.Length > 0 && card.Sources.All(source =>
            source.Url.IsAbsoluteUri && source.Url.Scheme == Uri.UriSchemeHttps && source.CheckedOn != default)),
        "Every memory card must include guidance and dated HTTPS references");
    Require(Enum.GetValues<MemoryKnowledge.Topic>().All(topic => MemoryKnowledge.Cards.Any(card =>
        card.Match is null && card.Topics.Contains(topic))), "Missing general guidance for a memory topic");

    Require(MemoryKnowledge.IdentifyTopic("Как разогнать мою оперативную память?") == MemoryKnowledge.Topic.Tuning,
        "Russian tuning request did not select hardware help");
    Require(MemoryKnowledge.IdentifyTopic("What is my current RAM speed?") == MemoryKnowledge.Topic.Speed,
        "English speed request did not select hardware help");
    Require(MemoryKnowledge.IdentifyTopic("Как настроить файл подкачки, если не хватает ОЗУ?") is null,
        "Paging question was misclassified as hardware tuning");
    Require(MemoryKnowledge.RequestsLocalConfiguration("Как мне разогнать ОЗУ?") &&
        !MemoryKnowledge.RequestsLocalConfiguration("Что такое XMP?"), "General help should not read the user's configuration");

    var configuration = new MemoryKnowledge.Configuration("ASRock", "H470M-HDV/M.2",
        "Intel(R) Core(TM) i7-10700KF CPU @ 3.80GHz", [new("DIMM0", "EXAMPLE-DDR4", "DDR4", 2933)]);
    var answer = MemoryKnowledge.Reply(MemoryKnowledge.Topic.Tuning, configuration);
    Require(answer.Text.Contains("максимальной скорости") && answer.Text.Contains("EXAMPLE-DDR4") &&
        answer.Sources.Any(source => source.Url.Host == "www.asrock.com"), "Verified configuration did not get its board card");

    foreach (var other in new[]
    {
        configuration with { BoardModel = "H470M-HDV" },
        configuration with { BoardModel = "H470M-HDV/M.2 R2.0" },
        configuration with { Processor = "Intel Core i7-10700K" },
        configuration with { Processor = "Intel Core i7-10700KFX" },
        configuration with { Processor = null }
    })
    {
        var unmatched = MemoryKnowledge.Reply(MemoryKnowledge.Topic.Tuning, other);
        Require(!unmatched.Text.Contains("максимальной скорости") && unmatched.Sources.All(source => source.Url.Host != "www.asrock.com"),
            "A related board or CPU was mistaken for the exact supported hardware");
    }

    var mixed = configuration with { Modules = [.. configuration.Modules, new("DIMM1", null, "DDR4", null)] };
    var partial = MemoryKnowledge.Reply(MemoryKnowledge.Topic.Tuning, mixed);
    Require(!partial.Text.Contains("максимальной скорости") && partial.Text.Contains("точную маркировку"),
        "Missing readings must not be reported as reaching the documented speed");
    Require(MemoryKnowledge.Reply(MemoryKnowledge.Topic.Expo, null).Sources.All(source => source.Url.Host == "www.amd.com"),
        "Generic EXPO help should link to AMD documentation");

    bool wasEnglish = UiText.IsEnglish;
    try
    {
        UiText.IsEnglish = true;
        var english = MemoryKnowledge.Reply(MemoryKnowledge.Topic.Speed, configuration);
        Require(english.Text.Contains("Motherboard and processor") && english.Text.Contains("MT/s") &&
            english.Text.Contains("highest speed listed"), "English memory reply is incomplete");
    }
    finally { UiText.IsEnglish = wasEnglish; }

    Console.WriteLine("PASS offline memory knowledge, hardware matching, missing readings and localisation");
}

static void CheckTempCleanup()
{
    var scratch = Directory.CreateTempSubdirectory("CoreShift-check-");
    try
    {
        string root = scratch.CreateSubdirectory("temp").FullName;
        using (var stop = new CancellationTokenSource())
        {
            stop.Cancel();
            try
            {
                DiskCleaner.Scan([root], DateTime.UtcNow.AddDays(-1), stop.Token);
                throw new InvalidOperationException("A cancelled scan returned a preview.");
            }
            catch (OperationCanceledException ex) when (ex.CancellationToken == stop.Token) { }
        }

        string stale = Path.Combine(root, "old.tmp");
        string excluded = Path.Combine(root, "excluded.tmp");
        string busy = Path.Combine(root, "busy.tmp");
        string changed = Path.Combine(root, "changed.tmp");
        string recent = Path.Combine(root, "new.tmp");
        string newlyBusy = Path.Combine(root, "newly-busy.tmp");
        foreach (string path in new[] { stale, busy, changed, recent, newlyBusy, excluded })
        {
            File.WriteAllText(path, "test");
            if (path != recent)
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-2));
        }

        using var busyHandle = File.Open(busy, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var scan = DiskCleaner.Scan([root, root, Path.Combine(root, "missing")], DateTime.UtcNow.AddDays(-1));
        Require(scan.Candidates.Count == 4 && scan.BusyFiles == 1 && scan.RecentFiles == 1 && scan.UnavailableFolders == 1,
            "Temp preview should distinguish old, busy and recent files and missing roots.");
        Require(File.Exists(stale), "Temp preview removed a file.");

        File.AppendAllText(changed, " changed");
        using var newlyBusyHandle = File.Open(newlyBusy, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var clean = DiskCleaner.Clean(scan.Candidates.Where(candidate => candidate.Path != excluded));
        Require(clean.DeletedFiles == 1 && clean.DeletedBytes == 4 && clean.BusyFiles == 1 && clean.SkippedFiles == 1,
            $"Unexpected cleanup result: {clean}.");
        Require(!File.Exists(stale) && File.Exists(changed) && File.Exists(recent) && File.Exists(busy) && File.Exists(newlyBusy),
            "Cleanup should leave changed, recent and busy files alone.");
        Require(File.Exists(excluded), "Cleanup deleted a file not selected for removal.");
        Console.WriteLine("PASS Temp preview, cancellation and selected cleanup");
        CheckTempLink(scratch.CreateSubdirectory("link-root").FullName, scratch.CreateSubdirectory("other").FullName);
    }
    finally
    {
        scratch.Delete(recursive: true);
    }
}

static void CheckTempDeleteAccess()
{
    var scratch = Directory.CreateTempSubdirectory("CoreShift-acl-check-");
    try
    {
        var folder = scratch.CreateSubdirectory("temp");
        var protectedFile = new FileInfo(Path.Combine(folder.FullName, "protected.tmp"));
        string removable = Path.Combine(folder.FullName, "removable.tmp");
        DateTime cutoff = DateTime.UtcNow.AddDays(-1);
        foreach (string path in new[] { protectedFile.FullName, removable })
        {
            File.WriteAllText(path, "test");
            File.SetLastWriteTimeUtc(path, cutoff.AddDays(-1));
        }

        var before = DiskCleaner.Scan([folder.FullName], cutoff);
        Require(before.Candidates.Count == 2, "Both test files should initially be removable.");

        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User!;
        var folderAcl = folder.GetAccessControl(AccessControlSections.Access);
        var fileAcl = protectedFile.GetAccessControl(AccessControlSections.Access);
        byte[] originalFolderAcl = folderAcl.GetSecurityDescriptorBinaryForm();
        byte[] originalFileAcl = fileAcl.GetSecurityDescriptorBinaryForm();
        folderAcl.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.DeleteSubdirectoriesAndFiles, AccessControlType.Deny));
        fileAcl.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.Delete, AccessControlType.Deny));
        try
        {
            folder.SetAccessControl(folderAcl);
            protectedFile.SetAccessControl(fileAcl);
            Require(File.ReadAllText(protectedFile.FullName) == "test", "The protected test file should still be readable.");

            var after = DiskCleaner.Scan([folder.FullName], cutoff);
            Require(after.Candidates.Count == 1 && after.Candidates[0].Path == removable && after.UnavailableFiles == 1,
                "A readable file without DELETE access must not show up as removable.");

            var result = DiskCleaner.Clean(before.Candidates);
            Require(result.DeletedFiles == 1 && result.DeniedFiles == 1 &&
                File.Exists(protectedFile.FullName) && !File.Exists(removable),
                $"Cleanup must report access revoked after preview and still remove the other file: {result}.");
        }
        finally
        {
            // Reloading each snapshot marks its access rules as modified for SetAccessControl.
            try
            {
                folderAcl.SetSecurityDescriptorBinaryForm(originalFolderAcl, AccessControlSections.Access);
                folder.SetAccessControl(folderAcl);
            }
            finally
            {
                if (File.Exists(protectedFile.FullName))
                {
                    fileAcl.SetSecurityDescriptorBinaryForm(originalFileAcl, AccessControlSections.Access);
                    protectedFile.SetAccessControl(fileAcl);
                }
            }
        }
    }
    finally
    {
        scratch.Delete(recursive: true);
    }
    Console.WriteLine("PASS Windows delete access in Temp preview and cleanup");
}

static void CheckExplorerCache()
{
    var scratch = Directory.CreateTempSubdirectory("CoreShift-check-");
    try
    {
        string root = Directory.CreateDirectory(Path.Combine(scratch.FullName, "Microsoft", "Windows", "Explorer")).FullName;
        string nested = Directory.CreateDirectory(Path.Combine(root, "nested")).FullName;
        string thumbnail = Path.Combine(root, "THUMBCACHE_96.DB");
        string icon = Path.Combine(root, "iCoNcAcHe_32.dB");
        string recent = Path.Combine(root, "thumbcache_recent.db");
        DateTime now = DateTime.UtcNow;

        foreach (string path in new[]
        {
            thumbnail, icon,
            Path.Combine(root, "thumbcache_other.txt"),
            Path.Combine(root, "iconcache_backup.db.bak"),
            Path.Combine(root, "unrelated.db"),
            Path.Combine(root, "not_thumbcache_96.db"),
            Path.Combine(nested, "thumbcache_nested.db"),
            Path.Combine(nested, "iconcache_nested.db")
        })
        {
            File.WriteAllText(path, "test");
            File.SetLastWriteTimeUtc(path, now.AddDays(-2));
        }
        File.WriteAllText(recent, "test");
        File.SetLastWriteTimeUtc(recent, now);

        DateTime cutoff = now.AddDays(-1);
        var thumbnails = DiskCleaner.ScanLocalCache(CleanupCategory.ExplorerThumbnails, scratch.FullName, cutoff);
        var icons = DiskCleaner.ScanLocalCache(CleanupCategory.ExplorerIcons, scratch.FullName, cutoff);
        Require(thumbnails.Candidates.Count == 1 && thumbnails.Candidates[0].Path == thumbnail && thumbnails.RecentFiles == 1,
            "Thumbnail preview should include only old top-level thumbnail databases and count the recent match.");
        Require(icons.Candidates.Count == 1 && icons.Candidates[0].Path == icon && icons.RecentFiles == 0,
            "Icon preview should include only old top-level icon databases.");
        Require(File.Exists(thumbnail) && File.Exists(icon), "Explorer preview removed a file.");
        Console.WriteLine("PASS Explorer cache preview");
    }
    finally
    {
        scratch.Delete(recursive: true);
    }
}

static void CheckDirectXCache()
{
    var scratch = Directory.CreateTempSubdirectory("CoreShift-check-");
    try
    {
        var cache = scratch.CreateSubdirectory("D3DSCache");
        string oldShader = Path.Combine(cache.CreateSubdirectory("game").FullName, "old.bin");
        string freshShader = Path.Combine(cache.FullName, "fresh.bin");
        string vendorShader = Path.Combine(scratch.CreateSubdirectory("NVIDIA/DXCache").FullName, "outside.bin");
        DateTime now = DateTime.UtcNow;
        foreach (string path in new[] { oldShader, freshShader, vendorShader })
        {
            File.WriteAllText(path, "shader");
            File.SetLastWriteTimeUtc(path, path == freshShader ? now : now.AddDays(-2));
        }

        var preview = DiskCleaner.ScanLocalCache(CleanupCategory.DirectXShaders, scratch.FullName, now.AddDays(-1));
        Require(preview.Candidates.Count == 1 && preview.Candidates[0].Path == oldShader && preview.RecentFiles == 1,
            "DirectX preview should include old shaders inside D3DSCache, not recent files or vendor caches.");
        Require(File.Exists(oldShader) && File.Exists(freshShader) && File.Exists(vendorShader),
            "DirectX preview must not remove files.");
        Console.WriteLine("PASS DirectX shader cache preview");
    }
    finally
    {
        scratch.Delete(recursive: true);
    }
}

static void CheckNvidiaCaches()
{
    var scratch = Directory.CreateTempSubdirectory("CoreShift-check-");
    try
    {
        var nvidia = scratch.CreateSubdirectory("NVIDIA");
        var dx = nvidia.CreateSubdirectory("DXCache");
        var gl = nvidia.CreateSubdirectory("GLCache");
        string dxShader = Path.Combine(dx.FullName, "dx.bin");
        string glShader = Path.Combine(gl.CreateSubdirectory("game").FullName, "gl.bin");
        string freshShader = Path.Combine(gl.FullName, "fresh.bin");
        string otherNvidia = Path.Combine(nvidia.CreateSubdirectory("OtherCache").FullName, "other.bin");
        string directX = Path.Combine(scratch.CreateSubdirectory("D3DSCache").FullName, "directx.bin");
        DateTime now = new(2025, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        foreach (string path in new[] { dxShader, glShader, freshShader, otherNvidia, directX })
        {
            File.WriteAllText(path, "shader");
            File.SetLastWriteTimeUtc(path, now.AddDays(path == freshShader ? -1 : -2));
        }

        var preview = DiskCleaner.ScanLocalCache(CleanupCategory.NvidiaShaders, scratch.FullName, now.AddDays(-1));
        Require(preview.Candidates.Count == 2 && preview.Candidates.Any(file => file.Path == dxShader) &&
            preview.Candidates.Any(file => file.Path == glShader) && preview.RecentFiles == 1,
            "NVIDIA preview must include old DXCache and GLCache files only, not fresh files, sibling NVIDIA folders, or D3DSCache.");
        Require(File.Exists(dxShader) && File.Exists(glShader), "NVIDIA preview must not remove shaders.");
        Console.WriteLine("PASS NVIDIA shader cache preview");
    }
    finally
    {
        scratch.Delete(recursive: true);
    }
}

static void CheckWindowsReports()
{
    var scratch = Directory.CreateTempSubdirectory("CoreShift-check-");
    try
    {
        string wer = Path.Combine(scratch.FullName, "Microsoft", "Windows", "WER");
        string archived = Path.Combine(Directory.CreateDirectory(Path.Combine(wer, "ReportArchive", "old")).FullName, "Report.wer");
        string queued = Path.Combine(Directory.CreateDirectory(Path.Combine(wer, "ReportQueue", "old")).FullName, "dump.mdmp");
        string recent = Path.Combine(Directory.CreateDirectory(Path.Combine(wer, "ReportQueue", "recent")).FullName, "Report.wer");
        string outside = Path.Combine(Directory.CreateDirectory(Path.Combine(wer, "Temp")).FullName, "unrelated.mdmp");
        DateTime now = new(2025, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        foreach (string path in new[] { archived, queued, recent, outside })
        {
            File.WriteAllText(path, "report");
            File.SetLastWriteTimeUtc(path, now.AddDays(path == recent ? -30 : -31));
        }

        var archive = DiskCleaner.ScanWindowsReports(CleanupCategory.WerArchive, scratch.FullName, now);
        var queue = DiskCleaner.ScanWindowsReports(CleanupCategory.WerQueue, scratch.FullName, now);
        Require(archive.Candidates.Count == 1 && archive.Candidates[0].Path == archived,
            "Archived report preview must not include queued reports or other WER folders.");
        Require(queue.Candidates.Count == 1 && queue.Candidates[0].Path == queued && queue.RecentFiles == 1,
            "Queued report preview must exclude the archive, other WER folders, and files not older than 30 days.");
        Require(File.Exists(archived) && File.Exists(queued), "WER preview must not remove reports.");
        Console.WriteLine("PASS Windows error report previews");
    }
    finally
    {
        scratch.Delete(recursive: true);
    }
}

static void CheckFontCache()
{
    var scratch = Directory.CreateTempSubdirectory("CoreShift-check-");
    try
    {
        string windows = scratch.FullName;
        var serviceCache = Directory.CreateDirectory(Path.Combine(windows, "ServiceProfiles", "LocalService", "AppData", "Local", "FontCache"));
        var system = scratch.CreateSubdirectory("System32");
        string serviceFont = Path.Combine(serviceCache.FullName, "fOnTcAcHe-System.dAt");
        string systemFont = Path.Combine(system.FullName, "FNTCACHE.DAT");
        string locked = Path.Combine(serviceCache.FullName, "FontCache-locked.dat");
        string[] excluded =
        [
            Path.Combine(serviceCache.FullName, "FontCache-System.dat.bak"),
            Path.Combine(serviceCache.FullName, "unrelated.dat"),
            Path.Combine(serviceCache.CreateSubdirectory("nested").FullName, "FontCache-nested.dat"),
            Path.Combine(system.FullName, "FontCache-other.dat"),
            Path.Combine(system.CreateSubdirectory("nested").FullName, "FNTCACHE.DAT"),
            Path.Combine(scratch.CreateSubdirectory("Fonts").FullName, "example.ttf")
        ];
        foreach (string path in excluded)
            File.WriteAllText(path, "leave intact");
        File.WriteAllText(serviceFont, "cache");
        File.WriteAllText(systemFont, "cache");
        File.WriteAllText(locked, "cache");

        using var openCache = File.Open(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var preview = DiskCleaner.ScanWindowsFontCache(windows);
        Require(preview.Candidates.Count == 2 && preview.Candidates.Any(file => file.Path == systemFont) &&
            preview.Candidates.Any(file => file.Path == serviceFont),
            "Font cache preview must include only the exact system cache and unlocked top-level service cache databases.");
        Require(File.Exists(serviceFont) && File.Exists(systemFont) && excluded.All(File.Exists),
            "Font cache preview must not remove files.");
        Console.WriteLine("PASS Windows font cache preview");
    }
    finally
    {
        scratch.Delete(recursive: true);
    }
}

static void CheckTempLink(string root, string target)
{
    string link = Path.Combine(root, "link");
    try
    {
        Directory.CreateSymbolicLink(link, target);
    }
    catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
    {
        Console.WriteLine($"SKIP Temp link check: {ex.Message}");
        return;
    }

    try
    {
        string file = Path.Combine(target, "old.tmp");
        File.WriteAllText(file, "outside the cleanup root");
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-2));
        var scan = DiskCleaner.Scan([root], DateTime.UtcNow.AddDays(-1));
        Require(scan.SkippedLinks == 1 && scan.Candidates.Count == 0 && File.Exists(file),
            "Temp preview should skip a directory link.");
        Console.WriteLine("PASS Temp directory link");
    }
    finally
    {
        Directory.Delete(link);
    }
}

static void CheckTweakRestore()
{
    string path = $@"SOFTWARE\CoreShift.Checks.{Guid.NewGuid():N}";
    try
    {
        using var testHive = Registry.CurrentUser.CreateSubKey(path);
        var tweak = new WindowsTweak("test", "", "", "", RegistryHive.CurrentUser, "Policy", "Setting", 0);
        using var policy = testHive.CreateSubKey(tweak.Key);
        foreach (string id in new[] { "windows-uac", "explorer-smartscreen" })
        {
            var protection = tweak with { Id = id, Configurable = true, MinimumValue = 0, MaximumValue = 1 };
            try
            {
                TweaksEngine.Change(testHive, protection, "Backups", restore: false);
                throw new Exception("Protection must not be disabled by a tweak.");
            }
            catch (InvalidOperationException)
            {
                Require(policy.GetValue(tweak.ValueName) is null, "Protection value changed.");
            }
        }

        Require(TweaksEngine.Change(testHive, tweak, "Backups", restore: false), "Could not apply to an absent value.");
        Require(!TweaksEngine.Change(testHive, tweak, "Backups", restore: false), "Repeated apply should keep the original backup.");
        Require(TweaksEngine.Change(testHive, tweak, "Backups", restore: true) && policy.GetValue(tweak.ValueName) is null,
            "Restore should remove a value that was originally absent.");

        policy.SetValue(tweak.ValueName, 3);
        Require(TweaksEngine.Change(testHive, tweak, "Backups", restore: false), "Could not apply over the original value.");
        policy.SetValue(tweak.ValueName, 2);
        try
        {
            TweaksEngine.Change(testHive, tweak, "Backups", restore: true);
            throw new Exception("Restore overwrote an external change.");
        }
        catch (InvalidOperationException)
        {
            Require(policy.GetValue(tweak.ValueName) is 2, "The external registry value changed.");
        }

        policy.SetValue(tweak.ValueName, 0);
        Require(TweaksEngine.Change(testHive, tweak, "Backups", restore: true) && policy.GetValue(tweak.ValueName) is 3,
            "Restore should recreate the exact original DWORD.");

        var limit = tweak with { Id = "limit", AppliedValue = 20, Configurable = true };
        Require(TweaksEngine.Change(testHive, limit, "Backups", restore: false) && policy.GetValue(limit.ValueName) is 20,
            "The configurable policy should apply the requested limit.");
        Require(TweaksEngine.Change(testHive, limit with { AppliedValue = 55 }, "Backups", restore: false) &&
            policy.GetValue(limit.ValueName) is 55, "The applied limit should be editable.");
        Require(TweaksEngine.Change(testHive, limit, "Backups", restore: true) && policy.GetValue(limit.ValueName) is 3,
            "Restore should use the saved applied limit and retain the original value across edits.");

        using (var backups = testHive.OpenSubKey("Backups", writable: true)!)
            backups.SetValue(limit.Id, "3|55|20");
        policy.SetValue(limit.ValueName, 20);
        Require(TweaksEngine.Change(testHive, limit, "Backups", restore: true) && policy.GetValue(limit.ValueName) is 3,
            "Restore should recover when a limit change was interrupted before writing the new value.");
        var diagnostics = TweaksEngine.DiagnosticData with { Key = tweak.Key, ValueName = "Diagnostics" };
        using (var backups = testHive.OpenSubKey("Backups", writable: true)!)
            backups.SetValue(diagnostics.Id, "absent");
        policy.SetValue(diagnostics.ValueName, 0);
        Require(TweaksEngine.Change(testHive, diagnostics with { AppliedValue = 1 }, "Backups", restore: false) &&
            policy.GetValue(diagnostics.ValueName) is 1, "The new diagnostic picker should accept legacy backups.");
        Require(TweaksEngine.Change(testHive, diagnostics with { AppliedValue = 3 }, "Backups", restore: false) &&
            policy.GetValue(diagnostics.ValueName) is 3, "Changing the diagnostic level should retain its original value.");
        Require(TweaksEngine.Change(testHive, diagnostics, "Backups", restore: true) &&
            policy.GetValue(diagnostics.ValueName) is null, "Restoring diagnostics should recreate the state from before the legacy change.");
        Require(TweaksEngine.SupportIssue("telemetry", "Professional", new Version(10, 0, 22631)) is not null,
            "Telemetry level 0 should be restricted by edition.");
        Require(TweaksEngine.SupportIssue("windows-spotlight", "Professional", new Version(10, 0, 22631)) is not null &&
            TweaksEngine.SupportIssue("windows-spotlight", "EnterpriseS", new Version(10, 0, 22631)) is null,
            "Spotlight should only be disabled through the policy on supported enterprise editions.");
        Require(TweaksEngine.SupportIssue("diagnostic-dumps", "Professional", new Version(10, 0, 18362)) is not null &&
            TweaksEngine.SupportIssue("diagnostic-dumps", "Professional", new Version(10, 0, 18363)) is null,
            "The dump policy must respect the documented build for Group Policy.");
        var appDiagnostics = TweaksEngine.DiagnosticPrivacyCatalog.Single(option => option.Id == "app-diagnostics") with { Key = tweak.Key };
        policy.SetValue(appDiagnostics.ValueName, 1, RegistryValueKind.DWord);
        Require(TweaksEngine.Change(testHive, appDiagnostics, "Backups", restore: false) && policy.GetValue(appDiagnostics.ValueName) is 2,
            "App diagnostics should use the documented Force Deny policy value.");
        Require(TweaksEngine.Change(testHive, appDiagnostics, "Backups", restore: true) && policy.GetValue(appDiagnostics.ValueName) is 1,
            "Restoring app diagnostics should keep the original consent policy.");
        Require(TweaksEngine.SupportIssue("game-dvr", "Professional", new Version(10, 0, 22631)) is not null,
            "The Game DVR policy should be restricted to Windows 10.");
        Require(TweaksEngine.SupportIssue("notification-center", "Professional", new Version(10, 0, 19043, 1201)) is not null &&
            TweaksEngine.SupportIssue("notification-center", "Professional", new Version(10, 0, 19043, 1202)) is null,
            "The older Windows 10 builds require the taskbar policy update.");
        Require(TweaksEngine.SupportIssue("background-download-limit", "Professional", new Version(10, 0, 17134)) is null &&
            TweaksEngine.SupportIssue("background-download-limit", "Core", new Version(10, 0, 26100)) is not null,
            "The download limit policy should respect the documented build and edition.");
        Require(TweaksEngine.SupportIssue("search-highlights", "Professional", new Version(10, 0, 22000, 1760)) is not null &&
            TweaksEngine.SupportIssue("search-highlights", "Professional", new Version(10, 0, 22000, 1761)) is null,
            "The original Windows 11 release needs the Search Highlights update.");
        foreach (var option in TweaksEngine.AppPrivacyCatalog.Concat(TweaksEngine.ExplorerCatalog).Concat(TweaksEngine.TaskbarCatalog))
        {
            var entry = option with { Key = tweak.Key };
            Require(TweaksEngine.Change(testHive, entry, "Backups", restore: false) &&
                Equals(policy.GetValue(entry.ValueName), entry.AppliedValue), $"Could not apply {entry.Id} in the test hive.");
            Require(TweaksEngine.Change(testHive, entry, "Backups", restore: true) && policy.GetValue(entry.ValueName) is null,
                $"Could not restore {entry.Id} in the test hive.");
        }
        Require(TweaksEngine.SupportIssue("hide-task-view", "Professional", new Version(10, 0, 22000)) is not null &&
            TweaksEngine.SupportIssue("hide-task-view", "Professional", new Version(10, 0, 22621)) is null,
            "Task View policy must respect the Windows 11 22H2 boundary.");
        Console.WriteLine("PASS registry apply, conflicts and restore");
    }
    finally
    {
        Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
    }
}

static void CheckFocusSelection()
{
    string first = FocusSelection.Key(@"D:\Games\play.exe")!;
    string second = FocusSelection.Key(@"C:\Games\play.exe")!;
    Require(first == FocusSelection.Key(@"d:\games\PLAY.exe") && first != second &&
        FocusSelection.Key(null) is null, "A focus group must distinguish paths, not filename case.");
    Require(FocusSelection.Match([first], [(106, second), (123, first), (127, null)]).SetEquals([123]) &&
        FocusSelection.Match([first], [(123, first), (127, first)]).Count == 0 &&
        FocusSelection.Match([first], [(123, second)]).Count == 0, "Skip ambiguous or replaced targets.");
}

static void CheckLoadTimeline()
{
    var chart = new LoadTimeline();
    var ram = new PhysicalMemory(100, 45);
    var commit = new MemoryCommit(60, 70, 100);
    OverviewSignal Signal() => chart.Assess(ram, commit, 50, 100);
    chart.Add(0, null, ram);
    chart.Add(5000, 100, ram);
    Require(Signal() == OverviewSignal.Waiting, "A CPU spike cannot trigger a recommendation.");
    chart.Add(9000, 100, ram);
    chart.Add(10000, 0, ram);
    Require(chart.RecentCpu == 90 && Signal() == OverviewSignal.Cpu, "CPU intervals must use elapsed time.");
    Require(chart.Assess(ram, commit, 10, 100) == OverviewSignal.Storage &&
        chart.Assess(new(100, 10), commit, 10, 100) == OverviewSignal.Ram &&
        chart.Assess(ram, new(95, 99, 100), 10, 100) == OverviewSignal.Commit, "Low reserves must be distinguished.");
    chart.Add(30000, 100, ram);
    Require(chart.Samples.Single().Cpu is null && Signal() == OverviewSignal.Waiting, "Drop stale history after sleep.");
    for (int i = 31; i <= 100; ++i) chart.Add(i * 1000, 20, ram);
    Require(chart.Samples.Count() == 61 && Signal() == OverviewSignal.Quiet &&
        chart.Assess(null, commit, 50, 100) == OverviewSignal.Incomplete, "Require data for an all-clear.");
    chart.Add(101000, null, null);
    Require(chart.RecentCpu is null && Signal() == OverviewSignal.Incomplete, "An unavailable sample cannot stand in for zero.");
}

static void CheckPagefileIncrease()
{
    const string windowsDrive = @"C:\";
    const string systemFile = @"C:\pagefile.sys";
    const string otherFile = @"D:\pagefile.sys";
    const string setting = "PagingFiles";
    string[] automatic = [@"?:\pagefile.sys"];
    var active = new PagefileUsage[] { new(otherFile, 1024, 0, 0), new(systemFile, 4096, 0, 0) };
    var target = PagefileIncrease.SelectTarget(automatic, windowsDrive, active);
    Require(target.Automatic && target.Path == systemFile && target.Allocated == 4096 && target.Position == 1 &&
        target.OtherEntries.SequenceEqual([$"{otherFile} 0 0"]), "The automatic configuration must retain other active paging files.");

    string[] manual = [$"{otherFile} 512 2048", $"{systemFile} 2048 16384"];
    target = PagefileIncrease.SelectTarget(manual, windowsDrive, active);
    Require(!target.Automatic && target.Maximum == 16384 && target.Position == 1 &&
        target.OtherEntries.SequenceEqual([manual[0]]), "The system volume is preferred and other manual entries must be preserved.");
    var state = new PagefileIncrease.State(target, false, 4097, 8192, 12288, 12288, 0, null);
    Require(!state.Accepts(8192, 12288) && !state.Accepts(8192, 16384),
        "An increase must not lower a manual maximum to fit the reserve.");
    state = state with { Capacity = 18000 };
    Require(state.Accepts(8192, 16384) && !state.Accepts(4096, 16384) && !state.Accepts(8192, 18001) &&
        !state.Accepts(17000, 16384), "Respect the bounds for both sizes.");
    Require(PagefileIncrease.CapacityWithReserve(3UL * 1024 * 1024 * 1024, 4096) == 5120 &&
        PagefileIncrease.CapacityWithReserve(1024UL * 1024 * 1024, 4096) == 4096,
        "The suggested growth must reserve 2 GiB and allow no growth when below the reserve.");

    string path = $@"SOFTWARE\CoreShift.PagefileChecks.{Guid.NewGuid():N}";
    try
    {
        using var hive = Registry.CurrentUser.CreateSubKey(path);
        using var settings = hive.CreateSubKey("Settings");
        using var backups = hive.CreateSubKey("Backups");
        settings.SetValue(setting, automatic, RegistryValueKind.MultiString);
        Require(PagefileIncrease.UpdateConfiguration(settings, backups, automatic, manual), "The new configuration should be written.");

        string[] external = [$"{systemFile} 8192 16384"];
        settings.SetValue(setting, external, RegistryValueKind.MultiString);
        try
        {
            PagefileIncrease.UpdateConfiguration(settings, backups, external, null);
            throw new Exception("Restore overwrote an external change.");
        }
        catch (InvalidOperationException)
        {
            Require(((string[])settings.GetValue(setting)!).SequenceEqual(external), "The external configuration must be retained.");
        }

        settings.SetValue(setting, manual, RegistryValueKind.MultiString);
        Require(PagefileIncrease.UpdateConfiguration(settings, backups, manual, null) &&
            ((string[])settings.GetValue(setting)!).SequenceEqual(automatic), "Restore must recover the exact automatic configuration.");
        settings.DeleteValue(setting);
        Require(PagefileIncrease.UpdateConfiguration(settings, backups, null, manual) &&
            PagefileIncrease.UpdateConfiguration(settings, backups, manual, null) && settings.GetValue(setting) is null,
            "Restore must remove a value that was originally absent.");
        settings.SetValue(setting, manual, RegistryValueKind.MultiString);
        foreach (object corrupted in new object[] { 1, """{"Applied":["C:\\pagefile.sys 2048 16384"]}""",
            """{"Original":[null],"Applied":["C:\\pagefile.sys 2048 16384"]}""" })
        {
            backups.SetValue("pagefile-increase", corrupted);
            try
            {
                PagefileIncrease.UpdateConfiguration(settings, backups, manual, null);
                throw new Exception("Restore accepted a corrupted page file backup.");
            }
            catch (InvalidDataException)
            {
                Require(((string[])settings.GetValue(setting)!).SequenceEqual(manual) && backups.GetValue("pagefile-increase") is not null,
                    "A corrupted backup must leave both the live settings and the backup intact.");
            }
        }
        Console.WriteLine("PASS pagefile sizing, conflicts and restore");
    }
    finally { Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false); }
}

static void CheckPagefileAdvice()
{
    const ulong gib = 1024 * 1024 * 1024;
    var commit = new MemoryCommit(10 * gib, 12 * gib, 16 * gib);
    var dump = new CrashDumpSettings(1, false);
    string advice = MemoryAndPagefileManager.ExplainManualSizing(8 * gib, commit, dump);
    Require(advice.Contains("4096") && advice.Contains("8449"), "Manual advice must include the observed workload and full dump requirements.");
    Require(commit.AvailableBytes == 6 * gib && (commit with { CurrentBytes = 17 * gib }).AvailableBytes == 0,
        "Commit headroom must use current commit, and clamp at zero.");
    advice = MemoryAndPagefileManager.ExplainManualSizing(null, commit, dump);
    Require(!advice.Contains("4096") && advice.Contains("нужны объём ОЗУ"), "Unknown RAM should be reported as unknown.");
    Console.WriteLine("PASS pagefile advice");
}

static void CheckProcessMemoryTrim()
{
    using var child = StartIdleChild();
    try
    {
        DateTime started = child.StartTime.ToUniversalTime();
        bool rejected = false;
        try { MemoryOptimizer.TrimWorkingSet(child.Id, started.AddSeconds(-1)); }
        catch (InvalidOperationException) { rejected = true; }
        Require(rejected, "The trim operation must reject a reused PID.");

        var (before, after) = MemoryOptimizer.TrimWorkingSet(child.Id, started);
        Require(before > 0 && after.HasValue && !child.HasExited,
            "Trim must measure the working set of the same process before and after, while it remains running.");
        Console.WriteLine("PASS process memory trim and identity");
    }
    finally
    {
        if (!child.HasExited)
            child.Kill();
    }
}

static void CheckContextProfile()
{
    using var child = StartIdleChild();
    try
    {
        _ = ContextProfileManager.ReadForegroundProcessId();
        var initial = child.PriorityClass;
        var desired = initial == ProcessPriorityClass.AboveNormal ? ProcessPriorityClass.BelowNormal : ProcessPriorityClass.AboveNormal;
        var profile = new ContextProfileManager(child.ProcessName, desired);
        var log = new List<string>();
        profile.Observe(Environment.ProcessId, log.Add);
        (int Pid, DateTime CreatedUtc)? focused = null;
        profile.Observe(child.Id, log.Add, (pid, startedUtc) => focused = (pid, startedUtc));
        child.Refresh();
        Require(focused == (child.Id, child.StartTime.ToUniversalTime()),
            "The focus profile must report the identity of the process that entered focus.");
        Require(child.PriorityClass == desired, string.Join(Environment.NewLine, log));

        profile.Observe(Environment.ProcessId, log.Add);
        child.Refresh();
        Require(child.PriorityClass == initial, "Losing focus did not restore the priority.");

        profile.Observe(child.Id, log.Add);
        Require(profile.Restore(log.Add), "Stopping the profile failed to restore priority.");
        child.Refresh();
        Require(child.PriorityClass == initial, "Stopping the profile did not restore priority.");
        MemoryOptimizer.TrimWorkingSet(child.Id);

        profile.Observe(null, log.Add);
        profile.Observe(child.Id, log.Add);
        child.StandardInput.Close();
        Require(child.WaitForExit(5000), "The verification child did not stop.");
        profile.Observe(null, log.Add);
        Require(profile.Restore(log.Add), "The profile should recover when the tracked process exits.");
        Console.WriteLine("PASS priority on focus change, stop and process exit");
    }
    finally
    {
        if (!child.HasExited)
            child.Kill();
    }
}

static void CheckContextProfileStopsOnSelectedExit()
{
    using var selected = StartIdleChild();
    using var other = StartIdleChild();
    using var mutex = new Mutex();
    using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
    var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    Task<ContextProfileManager.WatchResult>? watching = null;
    try
    {
        var identity = new ContextProfileManager.SelectedProcess(selected.Id, selected.StartTime.ToUniversalTime());
        var stale = new ContextProfileManager(selected.ProcessName, ProcessPriorityClass.AboveNormal,
            selected: identity with { StartedUtc = identity.StartedUtc.AddSeconds(-1) });
        var staleResult = stale.Watch(mutex, stop.Token, () => throw new InvalidOperationException("The PID belonged to a different process."),
            _ => { });
        Require(staleResult is { Restored: true, ProcessExited: true }, "A stale selection must be treated as closed.");

        var profile = new ContextProfileManager(selected.ProcessName, ProcessPriorityClass.AboveNormal, selected: identity);
        bool focused = false;
        profile.Observe(other.Id, _ => { }, (_, _) => focused = true);
        Require(!focused, "Another instance of the same executable must not receive the selected profile.");

        // The selected child has no window. Its exit must stop the watcher even without a focus change.
        watching = Task.Run(() => profile.Watch(mutex, stop.Token, started.SetResult, _ => { }));
        var first = Task.WhenAny(started.Task, watching, Task.Delay(TimeSpan.FromSeconds(5))).GetAwaiter().GetResult();
        if (first == watching)
        {
            var result = watching.GetAwaiter().GetResult();
            throw new InvalidOperationException($"The selected profile ended before startup: {result}.");
        }
        Require(first == started.Task, "The selected profile did not start.");
        Require(!watching.IsCompleted, "A running background application must keep its profile.");
        selected.StandardInput.Close();
        Require(watching.Wait(TimeSpan.FromSeconds(5)) && watching.Result is { Restored: true, ProcessExited: true },
            "The profile did not stop automatically after its selected process exited.");
        Require(!other.HasExited, "A running instance of the same executable must not affect automatic stop.");

        using var manualStop = new CancellationTokenSource();
        var next = new ContextProfileManager(other.ProcessName, ProcessPriorityClass.AboveNormal,
            selected: new ContextProfileManager.SelectedProcess(other.Id, other.StartTime.ToUniversalTime()));
        Require(next.Watch(mutex, manualStop.Token, manualStop.Cancel, _ => { }) is { Restored: true, ProcessExited: false },
            "An automatically stopped profile must release control for the next profile.");
        Console.WriteLine("PASS automatic focus profile stop on selected background process exit");
    }
    finally
    {
        stop.Cancel();
        if (!selected.HasExited)
            selected.Kill();
        if (!other.HasExited)
            other.Kill();
        if (watching is { IsCompleted: false })
            watching.Wait(TimeSpan.FromSeconds(5));
    }
}

static void CheckFocusProfilePhases()
{
    using var child = StartIdleChild();
    using var mutex = new Mutex();
    using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    using var baselineObserved = new ManualResetEventSlim();
    int active = 0;
    var original = child.PriorityClass;
    var desired = original == ProcessPriorityClass.AboveNormal ? ProcessPriorityClass.BelowNormal : ProcessPriorityClass.AboveNormal;
    var identity = new ContextProfileManager.SelectedProcess(child.Id, child.StartTime.ToUniversalTime());
    var profile = new ContextProfileManager(child.ProcessName, desired, selected: identity);
    var watch = Task.Run(() => profile.Watch(mutex, stop.Token, () => { }, _ => { },
        applyProfile: () =>
        {
            if (Volatile.Read(ref active) != 0)
                return true;
            baselineObserved.Set();
            return false;
        }, followInBackground: true));
    try
    {
        ProcessPriorityClass ReadPriority()
        {
            child.Refresh();
            return child.PriorityClass;
        }

        Require(baselineObserved.Wait(3000) && ReadPriority() == original, "The baseline must leave the child priority untouched.");
        Volatile.Write(ref active, 1);
        Require(SpinWait.SpinUntil(() => ReadPriority() == desired, 3000), "The optimized phase must apply the priority.");
        stop.Cancel();
        Require(watch.Wait(3000) && watch.Result.Restored && ReadPriority() == original,
            "Ending the optimized phase must restore the original priority.");
        Console.WriteLine("PASS baseline/optimized priority gate and rollback");
    }
    finally
    {
        stop.Cancel();
        if (!watch.IsCompleted)
            watch.Wait(3000);
        if (!child.HasExited)
            child.Kill();
    }
}

static void CheckFocusProcessGroup()
{
    using var first = StartIdleChild();
    using var second = StartIdleChild();
    using var unselected = StartIdleChild();
    using var mutex = new Mutex();
    using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(12));
    second.PriorityClass = ProcessPriorityClass.BelowNormal;
    var originalSecond = second.PriorityClass;
    var originalUnselected = unselected.PriorityClass;
    var priority = ProcessPriorityClass.AboveNormal;
    var group = new ContextProfileManager(
        [new(first.Id, first.StartTime.ToUniversalTime()), new(second.Id, second.StartTime.ToUniversalTime())], priority);
    var updates = new System.Collections.Concurrent.ConcurrentQueue<ContextProfileManager.PriorityUpdate>();
    var watch = Task.Run(() => group.Watch(mutex, stop.Token, () => { }, _ => { }, followInBackground: true, priorityChanged: updates.Enqueue));
    try
    {
        ProcessPriorityClass ReadPriority(Process process)
        {
            process.Refresh();
            return process.PriorityClass;
        }

        Require(SpinWait.SpinUntil(() => ReadPriority(first) == priority && ReadPriority(second) == priority, 3000),
            "The priority must apply to both selected process identities.");
        Require(ReadPriority(unselected) == originalUnselected, "An unselected instance must retain its original priority.");
        Require(SpinWait.SpinUntil(() => updates.Count(update => update.State == ContextProfileManager.PriorityState.Applied) == 2, 1000),
            "The UI must receive confirmation for both applied priorities.");

        first.StandardInput.Close();
        Require(first.WaitForExit(3000), "The first selected process must exit.");
        Thread.Sleep(350);
        Require(!watch.IsCompleted && ReadPriority(second) == priority, "The remaining selected process must stay in the profile.");

        stop.Cancel();
        Require(watch.Wait(3000) && watch.Result.Restored && ReadPriority(second) == originalSecond,
            "Stopping must restore the surviving process.");
        Require(updates.Any(update => update.ProcessId == first.Id && update.State == ContextProfileManager.PriorityState.Exited) &&
            updates.Any(update => update.ProcessId == second.Id && update.State == ContextProfileManager.PriorityState.Restored),
            "The UI must distinguish a process exit from restored priority.");
        Console.WriteLine("PASS focus process group selection, survivor and rollback");
    }
    finally
    {
        stop.Cancel();
        if (!watch.IsCompleted)
            watch.Wait(3000);
        foreach (var child in new[] { first, second, unselected })
        {
            if (!child.HasExited)
                child.Kill();
        }
    }
}

static void CheckFocusMeasurements()
{
    var phase = new FocusPhaseMeasurement(4);
    long Tick(int seconds) => seconds * Stopwatch.Frequency;
    FocusObservation Sample(int seconds, double cpu, long ram, ulong headroom) =>
        new(Tick(seconds), TimeSpan.FromSeconds(cpu), ram, headroom);

    phase.Observe(Sample(0, 0, 100, 1000));
    phase.Observe(Sample(1, 2, 300, 700));
    phase.Observe(null);
    phase.Observe(Sample(6, 10, 200, 850));
    phase.Observe(Sample(7, 11, 400, 800));
    phase.Observe(Sample(12, 15, 2000, 100));
    var result = phase.ReadResult();
    Require(result is { Seconds: 2, Intervals: 2, CpuPercent: 37.5, AverageWorkingSet: 250, PeakWorkingSet: 400,
        MinimumCommitHeadroom: 700 }, "Focus metrics must exclude paused time and overdue samples, normalize CPU, and calculate memory statistics.");
    Console.WriteLine("PASS focus phase measurements and pause handling");
}

static Process StartIdleChild()
{
    string host = Environment.ProcessPath!;
    var start = new ProcessStartInfo(host)
    {
        UseShellExecute = false,
        CreateNoWindow = true,
        RedirectStandardInput = true
    };
    if (Path.GetFileNameWithoutExtension(host).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
    start.ArgumentList.Add("--idle");
    return Process.Start(start) ?? throw new InvalidOperationException("Could not start the verification child.");
}

static void Require(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}
