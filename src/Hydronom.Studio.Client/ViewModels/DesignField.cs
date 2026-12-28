using System.Text.Json.Nodes;
using Hydronom.Studio.Client.Localization;
using Hydronom.Studio.Client.Vehicles;

namespace Hydronom.Studio.Client.ViewModels;

public enum DesignFieldKind { Number, Vector, Flag, Text, Choice }

/// <summary>One member of the vehicle profile schema that the designer edits.</summary>
public sealed record DesignFieldSpec(string LabelKey, DesignFieldKind Kind, string Path, string Unit = "", double Step = 0.01, IReadOnlyList<string>? Choices = null);

/// <summary>Binds one schema member of the open package to an input. It holds no value of its own.</summary>
public sealed class DesignField(DesignFieldSpec spec, string file, string path, Func<VehiclePackageDocument?> package, Action<string, string, JsonNode?> write) : ObservableObject
{
    public DesignFieldSpec Spec => spec;
    public string Label => Localizer.Instance[spec.LabelKey];
    public string Unit => spec.Unit;
    public string LabelWithUnit => spec.Unit.Length > 0 ? $"{Label} ({spec.Unit})" : Label;
    public decimal Step => (decimal)spec.Step;
    public bool IsNumber => spec.Kind == DesignFieldKind.Number;
    public bool IsVector => spec.Kind == DesignFieldKind.Vector;
    public bool IsFlag => spec.Kind == DesignFieldKind.Flag;
    public bool IsText => spec.Kind == DesignFieldKind.Text;
    public bool IsChoice => spec.Kind == DesignFieldKind.Choice;
    public IReadOnlyList<string> Choices => spec.Choices ?? [];

    private JsonNode? Node(string member = "") => package()?.Get(file, member.Length == 0 ? path : $"{path}.{member}");
    private double Read(string member = "") => Node(member) is JsonValue v && v.TryGetValue<double>(out double d) ? d : 0;
    private void Write(double value, string member = "")
    {
        if (!double.IsFinite(value) || (Node(member) != null && value == Read(member))) return;
        // A vector that the file does not have yet is written whole.
        if (member.Length > 0 && Node() is not JsonObject) write(file, path, new JsonObject { ["x"] = 0.0, ["y"] = 0.0, ["z"] = 0.0, [member] = value });
        else write(file, member.Length == 0 ? path : $"{path}.{member}", JsonValue.Create(value));
    }

    public double Number { get => Read(); set => Write(value); }
    public double X { get => Read("x"); set => Write(value, "x"); }
    public double Y { get => Read("y"); set => Write(value, "y"); }
    public double Z { get => Read("z"); set => Write(value, "z"); }
    public bool Flag { get => Node() is JsonValue v && v.TryGetValue<bool>(out bool b) && b; set { if (value != Flag) write(file, path, JsonValue.Create(value)); } }
    public string Text
    {
        get => Node() is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
        set { if (value != null && value != Text) write(file, path, JsonValue.Create(value)); }
    }

    public void Refresh()
    {
        foreach (string name in new[] { nameof(Number), nameof(X), nameof(Y), nameof(Z), nameof(Flag), nameof(Text), nameof(Label), nameof(LabelWithUnit) }) Raise(name);
    }
}

/// <param name="NoteKey">Explains a limit of the schema, or null.</param>
public sealed record DesignSection(string TitleKey, IReadOnlyList<DesignField> Fields, string? NoteKey = null)
{
    public string Title => Localizer.Instance[TitleKey];
    public string Note => NoteKey is null ? "" : Localizer.Instance[NoteKey];
    public bool HasNote => NoteKey != null;
}

/// <summary>An actuator or sensor in the designer's lists.</summary>
public sealed class MountRow(string array, int index, VehicleMountedDevice device) : ObservableObject
{
    public string Array => array;
    public int Index => index;
    public VehicleMountedDevice Device { get; private set; } = device;
    public string Name => Device.Name;
    public string Kind => Device.Kind;
    public bool Enabled => Device.Enabled;
    public string HandleId => $"{array}:{index}";
    internal void Load(VehicleMountedDevice next) { Device = next; Raise(nameof(Name)); Raise(nameof(Kind)); Raise(nameof(Enabled)); }
}
