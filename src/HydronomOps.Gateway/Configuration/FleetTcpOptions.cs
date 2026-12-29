namespace HydronomOps.Gateway.Configuration;

/// <summary>Source of a joint operation. Off by default; the connection to a single Runtime does not depend on it.</summary>
public sealed class FleetTcpOptions
{
    public const string SectionName = "FleetTcp";

    public bool Enabled { get; set; }
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 5061;
    public int ReconnectDelayMs { get; set; } = 1000;
}
