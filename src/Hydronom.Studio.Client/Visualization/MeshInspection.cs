using System.Text;
using System.Text.Json;
using Hydronom.Contracts;

namespace Hydronom.Studio.Client.Visualization;

public delegate MeshReport MeshInspector(string file);

public readonly record struct MeshBox(Vector3SiV1 Min, Vector3SiV1 Max)
{
    public Vector3SiV1 Size => new(Max.X - Min.X, Max.Y - Min.Y, Max.Z - Min.Z);
    public Vector3SiV1 Center => new((Max.X + Min.X) / 2, (Max.Y + Min.Y) / 2, (Max.Z + Min.Z) / 2);
}

/// <summary>The renderer's own verdict on a glTF file. The box is in vehicle axes (forward, left, up) before any scale.</summary>
public sealed record MeshReport(int Triangles, MeshBox Box, IReadOnlyList<string> Warnings, string? Error)
{
    public Vector3SiV1 Size => Box.Size;
    public Vector3SiV1 Center => Box.Center;

    public static MeshReport Failed(string error) => new(0, default, [], error);

    /// <summary>Box after scale, rotation and offset, with the renderer's rotation order (yaw, pitch, roll).</summary>
    public MeshBox Placed(double scale, Vector3SiV1 rotationDeg, Vector3SiV1 offset)
    {
        static (double S, double C) Turn(double deg) => Math.SinCos(deg * Math.PI / 180);
        var ((sr, cr), (sp, cp), (sy, cy)) = (Turn(rotationDeg.X), Turn(rotationDeg.Y), Turn(rotationDeg.Z));
        var min = new[] { double.MaxValue, double.MaxValue, double.MaxValue };
        var max = new[] { double.MinValue, double.MinValue, double.MinValue };
        for (int i = 0; i < 8; i++)
        {
            double x = scale * ((i & 1) == 0 ? Box.Min.X : Box.Max.X), y = scale * ((i & 2) == 0 ? Box.Min.Y : Box.Max.Y), z = scale * ((i & 4) == 0 ? Box.Min.Z : Box.Max.Z);
            double[] p =
            [
                offset.X + cy * cp * x + (cy * sp * sr - sy * cr) * y + (cy * sp * cr + sy * sr) * z,
                offset.Y + sy * cp * x + (sy * sp * sr + cy * cr) * y + (sy * sp * cr - cy * sr) * z,
                offset.Z - sp * x + cp * sr * y + cp * cr * z
            ];
            for (int k = 0; k < 3; k++) (min[k], max[k]) = (Math.Min(min[k], p[k]), Math.Max(max[k], p[k]));
        }
        return new(new(min[0], min[1], min[2]), new(max[0], max[1], max[2]));
    }

    /// <summary>Asks the native renderer. A missing library is reported as an error, not thrown.</summary>
    public static MeshReport Inspect(string file)
    {
        try
        {
            byte[] path = Encoding.UTF8.GetBytes(file), report = new byte[8192];
            nint length = PInvokeNativeVizBackend.Shared.InspectMesh(path, report);
            return length <= 0 ? Failed($"Geometry check failed ({length})") : Parse(report.AsSpan(0, (int)length));
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return Failed(e.Message);
        }
    }

    public static MeshReport Parse(ReadOnlySpan<byte> json)
    {
        using var doc = JsonDocument.Parse(json.ToArray());
        var r = doc.RootElement;
        if (!r.GetProperty("ok").GetBoolean()) return Failed(r.GetProperty("error").GetString() ?? "");
        Vector3SiV1 V(string name) { var a = r.GetProperty(name); return new(a[0].GetDouble(), a[1].GetDouble(), a[2].GetDouble()); }
        return new(r.GetProperty("triangles").GetInt32(), new(V("min"), V("max")), r.GetProperty("warnings").EnumerateArray().Select(w => w.GetString() ?? "").ToArray(), null);
    }
}
