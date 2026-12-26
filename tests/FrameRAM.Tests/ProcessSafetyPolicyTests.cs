using Xunit;
using RamTune.Models;
using RamTune.Services;

namespace FrameRAM.Tests;

public sealed class ProcessSafetyPolicyTests
{
    [Theory]
    [InlineData("MsMpEng.exe")]
    [InlineData("csrss.exe")]
    [InlineData("Winlogon")]
    [InlineData("System")]
    [InlineData("SecurityHealthService.exe")]
    public void Critical_processes_are_detected_case_insensitively(string name)
    {
        Assert.True(ProcessSafetyPolicy.IsCriticalProcessName(name));
    }

    [Theory]
    [InlineData("MsMpEng.exe")]
    [InlineData("MpDefenderCoreService.exe")]
    [InlineData("NisSrv.exe")]
    [InlineData("lsass.exe")]
    public void Security_and_core_processes_are_never_terminable(string name)
    {
        Assert.True(ProcessSafetyPolicy.IsTerminationProtectedName(name));
        Assert.False(ProcessSafetyPolicy.CanTerminate(
            ProcessCategory.Background, 4321, name, @"C:\Windows\System32\" + name, 638000000000000000));
    }

    [Theory]
    [InlineData(ProcessCategory.System, 4321, "sample.exe", @"C:\Apps\sample.exe", 638000000000000000)]
    [InlineData(ProcessCategory.Background, 4, "sample.exe", @"C:\Apps\sample.exe", 638000000000000000)]
    [InlineData(ProcessCategory.Background, 4321, "sample.exe", @"C:\Apps\sample.exe", 0)]
    [InlineData(ProcessCategory.Background, 4321, "sample.exe", null, 638000000000000000)]
    [InlineData(ProcessCategory.Background, 4321, "other.exe", @"C:\Apps\sample.exe", 638000000000000000)]
    public void Incomplete_or_inconsistent_identity_fails_closed(
        ProcessCategory category, int pid, string exe, string? path, long startTime)
    {
        Assert.False(ProcessSafetyPolicy.CanTerminate(category, pid, exe, path, startTime));
    }

    [Fact]
    public void Ordinary_background_process_with_verified_identity_can_be_terminated()
    {
        Assert.True(ProcessSafetyPolicy.CanTerminate(
            ProcessCategory.Background,
            4321,
            "sample.exe",
            @"C:\Apps\sample.exe",
            638000000000000000));
    }

    [Fact]
    public void Ordinary_background_process_with_verified_identity_can_be_trimmed()
    {
        Assert.True(ProcessSafetyPolicy.CanTrim(
            ProcessCategory.Background,
            4321,
            "sample.exe",
            @"C:\Apps\sample.exe",
            638000000000000000,
            isExcluded: false,
            workingSetBytes: ProcessSafetyPolicy.MinSingleTrimBytes));
    }

    [Theory]
    [InlineData(ProcessCategory.Game, false, 100000000)]
    [InlineData(ProcessCategory.Foreground, false, 100000000)]
    [InlineData(ProcessCategory.Background, true, 100000000)]
    [InlineData(ProcessCategory.Background, false, 1000)]
    public void Protected_or_small_processes_cannot_be_trimmed(
        ProcessCategory category, bool isExcluded, long workingSetBytes)
    {
        Assert.False(ProcessSafetyPolicy.CanTrim(
            category,
            4321,
            "sample.exe",
            @"C:\Apps\sample.exe",
            638000000000000000,
            isExcluded,
            workingSetBytes));
    }

    [Fact]
    public void Process_without_verified_start_time_cannot_be_trimmed()
    {
        Assert.False(ProcessSafetyPolicy.CanTrim(
            ProcessCategory.Background,
            4321,
            "sample.exe",
            @"C:\Apps\sample.exe",
            0,
            isExcluded: false,
            workingSetBytes: 100000000));
    }

    [Theory]
    [InlineData("  sample.EXE ", "sample")]
    [InlineData("csrss", "csrss")]
    [InlineData(null, "")]
    [InlineData("", "")]
    public void Process_names_are_normalized(string? input, string expected)
    {
        Assert.Equal(expected, ProcessSafetyPolicy.NormalizeProcessName(input));
    }
}
