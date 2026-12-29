using Hydronom.Discovery;
using Xunit;

namespace Hydronom.Discovery.Tests;

public sealed class CliCommandTests
{
    [Fact]
    public void AllEightCommands_ExecuteAgainstVirtualSession()
    {
        string dir = Path.Combine(Path.GetTempPath(), "hydronom-discovery-cli-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            Assert.Equal(0, Run(dir, "--discover-simulated", "--scenario", "default", "--seed", "20261229", "--state-dir", dir));
            Assert.Equal(0, Run(dir, "--list-inventory", "--state-dir", dir, out var inventory));
            Assert.Contains("USB-GPS-SN-1001", inventory);
            Assert.Contains("null", inventory);
            Assert.Equal(0, Run(dir, "--show-capabilities", "--state-dir", dir, out var caps));
            Assert.Contains("capabilities=", caps);
            Assert.Equal(0, Run(dir, "--run-calibration", "--seed", "20261229", "--state-dir", dir));
            Assert.Equal(0, Run(dir, "--evaluate-calibration", "--state-dir", dir, out var eval));
            Assert.Contains("evaluated=", eval);
            Assert.Equal(0, Run(dir, "--run-calibration", "--seed", "20261230", "--state-dir", dir));
            Assert.Equal(0, Run(dir, "--evaluate-calibration", "--state-dir", dir));
            Assert.Equal(0, Run(dir, "--show-calibration-history", "--state-dir", dir, out var history));
            Assert.Contains("ImuBias", history);

            var session = new DiscoverySession();
            session.Load(dir);
            var imu = session.State.Inventory.Single(i => i.MountId == "imu_main");
            Assert.Equal(0, Run(dir, "--rollback-calibration", "--device", imu.InventoryKey, "--kind", "ImuBias", "--state-dir", dir));

            string report = Path.Combine(dir, "report.json");
            Assert.Equal(0, Run(dir, "--export-json", "--out", report, "--state-dir", dir));
            string json = File.ReadAllText(report);
            Assert.Contains("\"seed\": 20261229", json);
            Assert.Contains("USB-GPS-SN-1001", json);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static int Run(string dir, params string[] args) =>
        CliApp.Run(args, TextWriter.Null, TextWriter.Null);

    private static int Run(string dir, string a0, string a1, string a2, string a3, out string output)
    {
        var stdout = new StringWriter();
        int code = CliApp.Run(new[] { a0, a1, a2, a3 }, stdout, TextWriter.Null);
        output = stdout.ToString();
        return code;
    }

    private static int Run(string dir, string a0, string a1, string a2, out string output)
    {
        var stdout = new StringWriter();
        int code = CliApp.Run(new[] { a0, a1, a2 }, stdout, TextWriter.Null);
        output = stdout.ToString();
        return code;
    }

    private static int Run(string dir, string a0, string a1, out string output)
    {
        var stdout = new StringWriter();
        int code = CliApp.Run(new[] { a0, a1 }, stdout, TextWriter.Null);
        output = stdout.ToString();
        return code;
    }
}
