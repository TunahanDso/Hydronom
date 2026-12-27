namespace Hydronom.Core.Coordinates;

/// <summary>
/// Strongly-typed, validated identifier for a 3D coordinate reference frame.
/// </summary>
public readonly record struct FrameId : IComparable<FrameId>
{
    public const int MaxLength = 128;

    public static FrameId Map { get; } = new("map");
    public static FrameId Odom { get; } = new("odom");
    public static FrameId BaseLink { get; } = new("base_link");
    public static FrameId SensorLink { get; } = new("sensor_link");
    public static FrameId ImuLink { get; } = new("imu_link");
    public static FrameId GpsLink { get; } = new("gps_link");
    public static FrameId DepthLink { get; } = new("depth_link");
    public static FrameId LidarLink { get; } = new("lidar_link");

    public string Value { get; }

    public bool IsValid => !string.IsNullOrEmpty(Value);

    public FrameId(string value)
    {
        if (!TryValidate(value, out var error))
        {
            throw new ArgumentException(error, nameof(value));
        }

        Value = value;
    }

    public static FrameId Parse(string value) => new(value);

    public static bool TryParse(string? value, out FrameId frameId)
    {
        if (value is not null && TryValidate(value, out _))
        {
            frameId = new FrameId(value);
            return true;
        }

        frameId = default;
        return false;
    }

    public int CompareTo(FrameId other) =>
        string.Compare(Value, other.Value, StringComparison.Ordinal);

    public override string ToString() => Value ?? string.Empty;

    private static bool TryValidate(string? value, out string error)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            error = "FrameId cannot be null, empty, or whitespace.";
            return false;
        }

        if (value.Length > MaxLength)
        {
            error = $"FrameId exceeds maximum length of {MaxLength} characters.";
            return false;
        }

        if (!string.Equals(value, value.Trim(), StringComparison.Ordinal))
        {
            error = $"FrameId '{value}' must not contain leading or trailing whitespace.";
            return false;
        }

        if (value.StartsWith('/') || value.EndsWith('/') || value.Contains("//", StringComparison.Ordinal) ||
            value.Contains("..", StringComparison.Ordinal))
        {
            error = $"FrameId '{value}' contains an invalid path segment.";
            return false;
        }

        foreach (char c in value)
        {
            bool valid = (c >= 'a' && c <= 'z') ||
                         (c >= 'A' && c <= 'Z') ||
                         (c >= '0' && c <= '9') ||
                         c is '_' or '-' or '.' or '/';
            if (!valid)
            {
                error = $"FrameId '{value}' contains unsupported character '{c}'.";
                return false;
            }
        }

        error = string.Empty;
        return true;
    }
}

/// <summary>
/// Immutable metadata describing a registered coordinate frame.
/// </summary>
public readonly record struct FrameDescriptor(
    FrameId Id,
    CoordinateConvention Convention,
    bool IsDynamic = false)
{
    public bool IsValid => Id.IsValid && Enum.IsDefined(Convention);
}
