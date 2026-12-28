using System.Text.Json;
using Hydronom.Contracts;
using Hydronom.Studio.Client.ViewModels;
using Xunit;

namespace Hydronom.Studio.Tests;

public class WorkbenchTests
{
    [Fact]
    public void LiveSil_RejectsStaleOrReplay_AndRoundTripsToScrubbableHistory()
    {
        var vm = new StudioShellViewModel();
        var now = DateTimeOffset.UnixEpoch.AddDays(1);
        JsonElement Snapshot(int offset, bool replay = false) => JsonSerializer.SerializeToElement(new
        {
            runtimeConnected = true, lastVehicleTelemetryUtc = now.AddSeconds(offset),
            runtimeSensorState = new { vehicleId = "v", isSimulated = true, isReplay = replay },
            vehicleTelemetry = new { vehicleId = "v", x = offset, y = 0, z = 0, yawDeg = 1, pitchDeg = 2, rollDeg = 3 }
        });
        Assert.Throws<InvalidDataException>(() => vm.ObserveSimulation(Snapshot(-6), now, 0));
        Assert.Throws<InvalidDataException>(() => vm.ObserveSimulation(Snapshot(0,true), now, 0));
        vm.ObserveSimulation(Snapshot(-1), now, 0);
        vm.ObserveSimulation(Snapshot(0), now, 0);
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(path, vm.History.Select(f => f.ToCanonicalJson()));
            vm.LoadReplay(path);
            Assert.Equal(2, vm.Replay.Count);
            Assert.Equal(-1, vm.Replay[1].LocalOriginX);
            File.WriteAllLines(path, vm.History.Reverse().Select(f => f.ToCanonicalJson()));
            Assert.Throws<InvalidDataException>(() => vm.LoadReplay(path));
        }
        finally { File.Delete(path); }
    }
}
