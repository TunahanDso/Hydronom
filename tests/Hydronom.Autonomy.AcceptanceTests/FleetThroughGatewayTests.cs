using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using Hydronom.Contracts;
using HydronomOps.Gateway.Infrastructure.TcpIngress;
using HydronomOps.Gateway.Security;
using HydronomOps.Gateway.Services.State;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Hydronom.Autonomy.AcceptanceTests;

/// <summary>HYD-F12-01: three real Runtime processes of different kinds are seen through one Gateway.</summary>
[Collection("RuntimeAutonomyHost")]
public sealed class FleetThroughGatewayTests
{
    private static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    private static string Simulator()
    {
        string configuration = AppContext.BaseDirectory.Contains($"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}", StringComparison.Ordinal) ? "Release" : "Debug";
        return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/Hydronom.FleetSim/bin", configuration, "net8.0", "Hydronom.FleetSim.dll"));
    }

    [Fact]
    public async Task Three_vehicles_with_their_own_processes_are_seen_through_one_gateway_until_the_source_ends()
    {
        int port = FreePort();
        string folder = Path.Combine(Path.GetTempPath(), "hyd-fleet-gw-" + Guid.NewGuid().ToString("N"));
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["FleetTcp:Enabled"] = "true", ["FleetTcp:Port"] = port.ToString(), ["FleetTcp:ReconnectDelayMs"] = "100" });
        GatewayHostSetup.ConfigureServices(builder.Services, builder.Configuration, enableBackgroundIngress: false);
        builder.Services.AddHostedService<FleetIngressHostedService>();
        builder.Services.PostConfigure<GatewayAuthOptions>(o => o.AllowAnonymousLoopbackReadOnly = true);
        await using var app = builder.Build();
        GatewayHostSetup.ConfigurePipeline(app);
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First()) };

        var before = await http.GetFromJsonAsync<FleetStatusViewV1>(FleetStatusV1.Path);
        Assert.Null(before!.Status); // Nothing is invented before a source reports.

        var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string a in new[] { Simulator(), "run", "--seed", "1", "--stop-at", "90", "--publish", port.ToString(), "--out", folder, "--no-messages" }) start.ArgumentList.Add(a);
        using var simulator = Process.Start(start)!;
        try
        {
            var problems = simulator.StandardError.ReadToEndAsync();
            _ = simulator.StandardOutput.ReadToEndAsync();
            FleetStatusViewV1? full = null;
            var limit = Stopwatch.StartNew();
            while (limit.Elapsed < TimeSpan.FromMinutes(4) && !simulator.HasExited)
            {
                var view = await http.GetFromJsonAsync<FleetStatusViewV1>(FleetStatusV1.Path);
                if (view is { Connected: true, Status: { SimS: > 30 } s } && s.Vehicles.All(v => v.Detail is not null)) { full = view; break; }
                await Task.Delay(50);
            }
            Assert.True(full is not null, simulator.HasExited ? await problems : "The vehicles did not report in time");
            var status = full!.Status!;
            Assert.Equal(["air", "surface", "underwater"], status.Vehicles.Select(v => v.Medium).Order());
            Assert.Equal(3, status.Vehicles.Select(v => v.Detail!.RuntimePid).Distinct().Count());
            Assert.Equal(3, status.Vehicles.Select(v => v.Detail!.HydRustPid).OfType<int>().Distinct().Count());
            Assert.All(status.Vehicles, v => Assert.True(v.Online && v.Detail!.Estimate is not null && v.Detail.PhysicalOutputs == 0 && v.Detail.DecisionTruthReads == 0));
            // A survey from the air can only belong to the aircraft.
            string aircraft = status.Vehicles.Single(v => v.Medium == "air").Id;
            Assert.All(status.Tasks.Where(t => t.Kind == "survey" && t.Owner is not null), t => Assert.Equal(aircraft, t.Owner));
            Assert.Contains(status.Tasks, t => t.Kind == "survey" && t.Owner == aircraft);

            var one = await http.GetFromJsonAsync<FleetVehicleStatusV1>($"{FleetStatusV1.Path}/vehicles/{aircraft}");
            Assert.Equal(aircraft, one!.Id);
            Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(FleetStatusV1.Path + "/vehicles/nobody")).StatusCode);
            Assert.DoesNotContain("TruePosition", await http.GetStringAsync(FleetStatusV1.Path), StringComparison.OrdinalIgnoreCase);

            await simulator.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(4));
            FleetStatusViewV1? after = null;
            for (int i = 0; i < 100 && after is not { Connected: false }; i++, await Task.Delay(50)) after = await http.GetFromJsonAsync<FleetStatusViewV1>(FleetStatusV1.Path);
            Assert.False(after!.Connected);
            Assert.Equal(0, after.RejectedLines);
            Assert.True(after.Status!.SimS > status.SimS && after.ReceivedUtc < after.ObservedUtc);
        }
        finally
        {
            if (!simulator.HasExited) simulator.Kill(entireProcessTree: true);
            await app.StopAsync();
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void An_incomplete_an_older_or_a_double_named_state_is_not_taken()
    {
        static FleetStatusV1 State(string run, double t, params string[] ids) => new(run, "s", t, "AerialSurvey", "Running", [.. ids.Select(i => new FleetVehicleStatusV1(i, i, "air", true, null))], [], [], new(0, 0, 0, 0, 0, 0, 0, 0, false, false));
        var store = new GatewayFleetStore();
        var now = DateTimeOffset.UtcNow;
        Assert.True(store.TryAccept(State("a", 5, "x", "y"), now));
        Assert.False(store.TryAccept(State("a", 4, "x", "y"), now));
        Assert.False(store.TryAccept(State("a", 6, "x", "x"), now));
        Assert.False(store.TryAccept(State("a", 6), now));
        Assert.False(store.TryAccept(State("a", double.NaN, "x"), now));
        Assert.False(store.TryAccept(null, now));
        Assert.True(store.TryAccept(State("b", 1, "x"), now)); // Another run starts from the beginning.
        var view = store.View(now);
        Assert.Equal(("b", 2L, 5L), (view.Status!.RunId, view.ReceivedLines, view.RejectedLines));
    }
}
