using System.Text;
using System.Text.Json.Nodes;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Localization;
using Hydronom.Studio.Client.Projects;
using Hydronom.Studio.Client.Simulation;
using Hydronom.Studio.Client.Vehicles;
using Hydronom.Studio.Client.ViewModels;
using Hydronom.Studio.Client.Visualization;
using Xunit;

namespace Hydronom.Studio.Tests;

public sealed class VehicleDesignerTests : IDisposable
{
    private readonly string _home = Path.Combine(Path.GetTempPath(), $"hydronom-designer-{Guid.NewGuid():N}");
    private string Own => Path.Combine(_home, "Vehicles");
    private static readonly string Shipped = Path.Combine(Checkout(), "src", "Hydronom.Runtime", "Vehicles", "Profiles");
    private const string Mavera = "hydronom_usv_mavera_2026", Derun = "hydronom_uuv_main_2026";

    public VehicleDesignerTests() => Localizer.Instance.Use("en");
    public void Dispose() { if (Directory.Exists(_home)) Directory.Delete(_home, true); }

    private static string Checkout()
    {
        var at = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(at!.FullName, "Hydronom.sln"))) at = at.Parent;
        return at.FullName;
    }

    private static Dictionary<string, string> Contents(string directory) =>
        Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).ToDictionary(f => Path.GetRelativePath(directory, f), File.ReadAllText);

    public static TheoryData<string> Packages => new(Directory.EnumerateDirectories(Shipped).Select(d => Path.GetFileName(d)!));

    [Theory]
    [MemberData(nameof(Packages))]
    public void Copy_IsIndependent_AndNeverTouchesTheShippedPackage(string id)
    {
        string source = Path.Combine(Shipped, id);
        var before = Contents(source);
        var shipped = VehiclePackageDocument.Open(source, readOnly: true);
        Assert.Throws<InvalidOperationException>(() => shipped.Set("physical.json", "mass.massKg", 1.0));
        Assert.Throws<InvalidOperationException>(shipped.Save);

        var copy = shipped.CopyTo(Own, "Işık Ölçer 2", _ => false);
        Assert.Equal("isik_olcer_2", copy.ProfileId);
        Assert.Equal("isik_olcer_2_2", shipped.CopyTo(Own, "Işık Ölçer 2", _ => false).ProfileId);
        Assert.Equal(shipped.FileNames, copy.FileNames);
        copy.Set("physical.json", "mass.massKg", 12.5);
        copy.Save();
        var loaded = VehicleProfileCatalog.Load(copy.Directory, userPackage: true);
        Assert.Equal((12.5, "isik_olcer_2", Own), (loaded.MassKg, loaded.ProfileId, loaded.ProfilesRoot));
        Assert.DoesNotContain(id, string.Concat(Contents(copy.Directory).Where(f => Path.GetFileName(f.Key) is "manifest.json" or "identity.json").Select(f => f.Value)));
        Assert.Equal(before, Contents(source));
    }

    [Fact]
    public void Edits_KeepUnknownMembers_AndCanBeUndone()
    {
        var copy = VehiclePackageDocument.Open(Path.Combine(Shipped, Mavera), true).CopyTo(Own, "Edit", _ => false);
        copy.Set("actuation.json", "thrusters.0.customNote", "kept");
        copy.Save();
        copy = VehiclePackageDocument.Open(copy.Directory, false);
        double mass = copy.Get("physical.json", "mass.massKg")!.GetValue<double>();
        copy.Set("physical.json", "mass.massKg", 20.0);
        copy.Set("physical.json", "mass.massKg", 21.0); // Quick typing in one field is one step.
        copy.RemoveAt("actuation.json", "thrusters", 1);
        Assert.Equal(1, copy.Count("actuation.json", "thrusters"));
        copy.Undo();
        Assert.Equal(2, copy.Count("actuation.json", "thrusters"));
        copy.Undo();
        Assert.Equal(mass, copy.Get("physical.json", "mass.massKg")!.GetValue<double>());
        Assert.False(copy.IsDirty);
        copy.Redo();
        Assert.Equal(21.0, copy.Get("physical.json", "mass.massKg")!.GetValue<double>());
        copy.Save();
        Assert.Equal("kept", VehiclePackageDocument.Open(copy.Directory, true).Get("actuation.json", "thrusters.0.customNote")!.GetValue<string>());
    }

    [Fact]
    public void Bundle_RoundTrips_AndHostileNamesAreRefused()
    {
        var source = VehiclePackageDocument.Open(Path.Combine(Shipped, Derun), true);
        string file = Path.Combine(_home, "derun.vehicle.json");
        source.Export(file);
        var back = VehiclePackageDocument.Import(file);
        Assert.True(back.IsReadOnly);
        Assert.Equal(source.FileNames, back.FileNames);
        foreach (string name in source.FileNames) Assert.True(JsonNode.DeepEquals(source.Read(name), back.Read(name)));
        Assert.Equal(source.ProfileId, VehiclePackageDocument.Import(Path.Combine(Shipped, Derun, "manifest.json")).ProfileId);

        foreach (string name in new[] { "../evil.json", "C:/evil.json", "sub/evil.json", "evil.exe" })
        {
            var bundle = JsonNode.Parse(File.ReadAllText(file))!;
            bundle["files"]![name] = new JsonObject();
            string hostile = Path.Combine(_home, "hostile.json");
            File.WriteAllText(hostile, bundle.ToJsonString());
            Assert.Throws<InvalidDataException>(() => VehiclePackageDocument.Import(hostile));
        }
        File.WriteAllText(file, """{"schema":"something.else"}""");
        Assert.Throws<InvalidDataException>(() => VehiclePackageDocument.Import(file));
    }

    [Fact]
    public void SeparateSectionFile_WinsOverPhysicalJson_LikeInTheRuntime()
    {
        var derun = VehiclePackageDocument.Open(Path.Combine(Shipped, Derun), true);
        Assert.Equal(("buoyancy.json", ""), derun.Section("buoyancy"));
        Assert.Equal(("physical.json", "buoyancy"), VehiclePackageDocument.Open(Path.Combine(Shipped, Mavera), true).Section("buoyancy"));
        var copy = derun.CopyTo(Own, "B", _ => false);
        copy.Set("buoyancy.json", "centerOfBuoyancyM", new JsonObject { ["x"] = 0.0, ["y"] = 0.0, ["z"] = 0.321 });
        Assert.Contains("0.321", Encoding.UTF8.GetString(VehicleProfileCatalog.Describe(copy, true).RenderModelUtf8));
    }

    private (StudioAppViewModel App, Queue<Action> Posted) App(Func<string, string?, CancellationToken, Task<SilProfileReportV2>>? inspect = null)
    {
        var posted = new Queue<Action>();
        var app = new StudioAppViewModel(new StudioPaths(_home, Path.Combine(_home, "preferences.json")), Path.Combine(_home, "missing", "Hydronom.Runtime.dll"),
            a => { lock (posted) posted.Enqueue(a); }, _ => throw new InvalidOperationException(), Shipped);
        if (inspect != null) app.InspectProfile = inspect;
        return (app, posted);
    }

    [Fact]
    public async Task Designer_EditsACopy_AndTheProjectUsesTheSavedVehicle()
    {
        var (app, _) = App();
        await using var close = app;
        app.OpenSample();
        app.Document = StudioDocument.Vehicle;
        var d = app.Designer;
        Assert.True(d.IsReadOnly && !d.SaveCommand.CanExecute() && !d.AddActuatorCommand.CanExecute());
        Assert.NotNull(d.NextFrame());

        d.NewName = "My boat";
        d.CopyCommand.Execute();
        Assert.Equal("my_boat", app.DesignerVehicle?.ProfileId);
        Assert.Contains(app.Vehicles, v => v is { ProfileId: "my_boat", IsUserPackage: true });

        var mass = d.BodySections.SelectMany(s => s.Fields).Single(f => f.Spec.LabelKey == "prop.mass");
        mass.Number = 33;
        d.SelectedActuator = d.Actuators[0];
        d.DuplicateMountCommand.Execute();
        Assert.Equal(3, d.Actuators.Count);
        Assert.Equal(-d.Actuators[0].Device.PositionM.Y, d.Actuators[1].Device.PositionM.Y);
        d.MoveHandle(d.Actuators[1].HandleId, new(-0.4, 0.05));
        Assert.Equal((-0.4, 0.05), (d.Actuators[1].Device.PositionM.X, d.Actuators[1].Device.PositionM.Y));
        app.UndoCommand.Execute(); // The edit menu acts on the open document.
        Assert.NotEqual(-0.4, d.Actuators[1].Device.PositionM.X);

        app.DesignerVehicle = app.Vehicles.First(v => v.ProfileId == Derun);
        Assert.Equal("my_boat", d.Package!.ProfileId); // Unsaved work is not thrown away.
        Assert.False(d.UseCommand.CanExecute());
        d.SaveCommand.Execute();
        d.UseCommand.Execute();
        Assert.Equal(("my_boat", 33.0), (app.SelectedVehicle!.ProfileId, app.SelectedVehicle.MassKg));
        Assert.Equal(StudioDocument.Simulation, app.Document);

        mass.Number = 34;
        d.SaveCommand.Execute();
        Assert.Equal(34, app.SelectedVehicle!.MassKg);
        Assert.NotNull(app.NextFrame());
    }

    [Fact]
    public async Task Draft_IsJudgedByTheRuntime_WithoutBeingSaved()
    {
        var seen = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
        var (app, posted) = App((id, root, _) =>
        {
            if (id == "draft" && VehiclePackageDocument.Open(Path.Combine(root!, id), true).Get("physical.json", "mass.massKg")!.GetValue<double>() is 77 and var m) seen.TrySetResult(m);
            return Task.FromResult(new SilProfileReportV2(2, id, false, ["MASS: too heavy"], [], []));
        });
        await using var close = app;
        app.Document = StudioDocument.Vehicle;
        app.Designer.NewName = "Draft";
        app.Designer.CopyCommand.Execute();
        app.Designer.BodySections.SelectMany(s => s.Fields).Single(f => f.Spec.LabelKey == "prop.mass").Number = 77;
        await seen.Task.WaitAsync(TimeSpan.FromSeconds(10));
        for (int i = 0; i < 200 && !app.Designer.IsInvalid; i++)
        {
            await Task.Delay(20);
            while (true) { Action? next; lock (posted) if (!posted.TryDequeue(out next)) break; next(); }
        }
        Assert.Equal("MASS: too heavy", Assert.Single(app.Designer.Problems));
        Assert.True(app.Designer.Package!.IsDirty);
        Assert.NotEqual(77, VehiclePackageDocument.Open(app.Designer.Package.Directory, true).Get("physical.json", "mass.massKg")!.GetValue<double>());
    }

    [Fact]
    public async Task ImportedMesh_IsPlacedVisually_AndDoesNotChangePhysics()
    {
        var (app, _) = App();
        await using var close = app;
        app.Document = StudioDocument.Vehicle;
        var d = app.Designer;
        d.InspectMesh = f => File.Exists(f) ? new MeshReport(12, new(new(0, -0.5, 0), new(4, 0.5, 1)), [], null) : MeshReport.Failed("missing");
        Directory.CreateDirectory(_home);
        string file = Path.Combine(_home, "hull.glb");
        File.WriteAllText(file, "glb");
        Assert.Throws<InvalidOperationException>(() => d.ImportMesh(file)); // A shipped package stays unchanged.
        d.NewName = "Hull";
        d.CopyCommand.Execute();
        string physics = d.Package!.Read("physical.json")!.ToJsonString();
        d.ImportMesh(file);
        var mesh = d.Package.Get(VehiclePackageDocument.VisualFile, "mesh")!;
        double length = app.DesignerVehicle!.LengthM;
        Assert.Equal(length / 4, mesh["scale"]!.GetValue<double>(), 3);
        Assert.Equal(-length / 2, mesh["offsetM"]!["x"]!.GetValue<double>(), 2);
        Assert.Equal(physics, d.Package.Read("physical.json")!.ToJsonString());
        Assert.Contains("\"mesh\"", Encoding.UTF8.GetString(d.VehicleModel!));
        d.MeshSections[0].Fields.Single(f => f.Spec.LabelKey == "prop.meshRotation").Z = 90;
        Assert.Contains(d.MeshNotes, n => n == Localizer.Instance["design.meshAxisNote"]);
        d.RemoveMeshCommand.Execute();
        Assert.DoesNotContain("\"mesh\"", Encoding.UTF8.GetString(d.VehicleModel!));
        Assert.Throws<InvalidDataException>(() => d.ImportMesh(Path.Combine(_home, "a.obj")));
    }

    [Fact]
    public void MeshReport_PlacesTheBoxLikeTheRenderer_AndReadsNativeAnswers()
    {
        var r = MeshReport.Parse("""{"ok":true,"triangles":2,"min":[0,0,0],"max":[2,1,0.5],"warnings":["w"]}"""u8);
        var box = r.Placed(2, new(0, 0, 90), new(0, 0, 1));
        Assert.Equal((4.0, 2.0), (Math.Round(box.Max.Y, 9), Math.Round(box.Max.Z, 9)));
        Assert.Equal(-2, box.Min.X, 9);
        Assert.Equal("bad", MeshReport.Parse("""{"ok":false,"error":"bad"}"""u8).Error);
    }
}
