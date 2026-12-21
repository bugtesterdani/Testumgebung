using Xunit;

namespace Testumgebung.EntraBroker.Tests;

public sealed class BrokerLaunchTests
{
    [Theory]
    [InlineData("--help", true, false, "Help")]
    [InlineData("--help", false, false, "Help")]
    [InlineData("--standalone", true, false, "Standalone")]
    [InlineData("--standalone", false, false, "Standalone")]
    [InlineData("--setup", true, false, "PackagedSetup")]
    [InlineData("--setup", false, false, "Setup")]
    [InlineData("--setup-msix", true, false, "PackagedSetup")]
    [InlineData("--setup-msix", false, false, "PackagedSetup")]
    [InlineData("", true, false, "PackagedSetup")]
    [InlineData("", false, false, "Setup")]
    [InlineData("", false, true, "Service")]
    [InlineData("", true, true, "PackagedSetup")]
    [InlineData("--unknown", true, false, "Invalid")]
    public void Arguments_select_correct_launch_mode(string argument, bool packaged, bool service, string expected)
    {
        string[] args = argument.Length == 0 ? [] : [argument];
        Assert.Equal(expected, BrokerLaunch.Resolve(args, packaged, service).ToString());
    }

    [Fact]
    public void Multiple_arguments_do_not_accidentally_start_a_service_or_setup()
        => Assert.Equal(BrokerLaunchMode.Invalid, BrokerLaunch.Resolve(["--standalone", "--setup"], true, false));

    [Fact]
    public void Unpackaged_test_host_has_no_package_identity()
        => Assert.False(BrokerLaunch.HasPackageIdentity());
}
