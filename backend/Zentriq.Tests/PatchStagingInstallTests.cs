using Zentriq.Inventory;

namespace Zentriq.Tests;

/// <summary>TD-14 and TD-15. Every exit code was measured on Windows Server 2022 and 2025 (tests/patch-staging/Measure-Windows.ps1).</summary>
public class PatchStagingInstallTests
{
    private const int AlreadyInstalled = 0x00240006, NotApplicable = unchecked((int)0x80240017);

    [Theory]
    [InlineData(20348, "a.msu", false)]   // Server 2022: "DISM does not support installing MSU files online"
    [InlineData(17763, "a.MSU", false)]
    [InlineData(26100, "a.msu", true)]    // Server 2025
    [InlineData(20348, "a.cab", true)]
    public void Dism_installs_msu_files_only_from_build_26100(int build, string file, bool dism) =>
        Assert.Equal(dism, PatchStaging.DismInstalls(build, file));

    [Fact]
    public void Wusa_answers_are_told_apart()
    {
        Assert.Equal((true, false, false), Flags(PatchStaging.WusaOutcome(0)));
        Assert.Equal((true, true, false), Flags(PatchStaging.WusaOutcome(3010)));
        Assert.Equal((true, true, false), Flags(PatchStaging.WusaOutcome(0x00240005)));
        Assert.Equal((true, false, false), Flags(PatchStaging.WusaOutcome(AlreadyInstalled)));
        Assert.Contains("Already installed", PatchStaging.WusaOutcome(AlreadyInstalled).Message);
        Assert.Equal((false, false, true), Flags(PatchStaging.WusaOutcome(NotApplicable)));
        Assert.Contains("Not applicable", PatchStaging.WusaOutcome(NotApplicable).Message);
        Assert.Contains("Windows Update service", PatchStaging.WusaOutcome(unchecked((int)0x80070422)).Message);
        var other = PatchStaging.WusaOutcome(unchecked((int)0x80070005));
        Assert.Equal((false, false, false), Flags(other));
        Assert.Contains("0x80070005", other.Message);
    }

    [Fact]
    public void Success_of_dism_without_an_installed_update_is_not_a_success()
    {
        var r = PatchStaging.Decide([("windows10.0-kb5037016-x64.msu", PatchStaging.WusaOutcome(NotApplicable))]);
        Assert.Equal((false, false, true), Flags(r));
        Assert.Contains("Not applicable", r.Message);
    }

    [Fact]
    public void An_error_of_one_file_fails_the_update_and_names_the_file()
    {
        var r = PatchStaging.Decide([("a-kb1.msu", PatchStaging.WusaOutcome(0)), ("b-kb2.msu", PatchStaging.WusaOutcome(5))]);
        Assert.False(r.Ok);
        Assert.Contains("b-kb2.msu", r.Message);
    }

    [Fact]
    public void Net_framework_files_for_two_versions_need_only_one_that_fits()
    {
        var r = PatchStaging.Decide([("windows10.0-kb5137284-x64-ndp481_5c.msu", PatchStaging.WusaOutcome(NotApplicable)), ("windows10.0-kb5137287-x64-ndp48_f1.msu", PatchStaging.WusaOutcome(3010))]);
        Assert.Equal((true, true, false), Flags(r));
    }

    [Theory]
    [InlineData(NotApplicable, AlreadyInstalled, true)]    // measured on Server 2025: the old checkpoint no longer fits, the update is there
    [InlineData(0, NotApplicable, false)]                  // only the checkpoint was installed: the update itself is missing
    public void In_a_checkpoint_sequence_the_update_itself_decides(int checkpoint, int update, bool ok)
    {
        (string, (bool, bool, bool, string)) c = ("windows11.0-kb5043080-x64_95.msu", PatchStaging.WusaOutcome(checkpoint)), u = ("windows11.0-kb5143580-x64_bb.msu", PatchStaging.WusaOutcome(update));
        Assert.Equal(ok, PatchStaging.Decide([c, u]).Ok);
        Assert.Equal(ok, PatchStaging.Decide([u, c]).Ok);   // the catalog names the files in any order
    }

    [Fact]
    public void Files_are_installed_in_the_order_of_their_kb_numbers() =>
        Assert.Equal(["x-kb5043080-x64.msu", "x-kb5143580-x64.msu"], PatchStaging.InstallOrder(["x-kb5143580-x64.msu", "x-kb5043080-x64.msu"]));

    private static (bool, bool, bool) Flags((bool Ok, bool Reboot, bool NotApplicable, string Message) r) => (r.Ok, r.Reboot, r.NotApplicable);
}
