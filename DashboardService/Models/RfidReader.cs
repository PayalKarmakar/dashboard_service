namespace DashboardService.Models;

public class RfidReader
{
    public long ReaderId { get; set; }

    public string ReaderName { get; set; } = string.Empty;

    public string ReaderSerialNo { get; set; } = string.Empty;

    public string IpAddress { get; set; } = string.Empty;

    public int Port { get; set; }

    public string ReaderPurpose { get; set; } = "ENTRY";

    public bool IsActive { get; set; } = true;

    /// <summary>Raspberry Pi host/IP linked to this reader for relay lights.</summary>
    public string? PiHost { get; set; }

    public bool PiRelayEnabled { get; set; }

    /// <summary>How long entry/exit/unauthorized relays stay on (seconds).</summary>
    public int RelayDurationSeconds { get; set; } = 10;

    /// <summary>Last heartbeat from pi_relay_agent (UTC/local DB time).</summary>
    public DateTime? PiLastSeenAt { get; set; }

    /// <summary>Computed by service using UiSettings:PiOnlineWithinSeconds.</summary>
    public bool IsPiOnline { get; set; }

    public string Status => IsActive ? "Active" : "Inactive";

    public string ToggleActionText => IsActive ? "Deactivate" : "Activate";

    public string PurposeDisplay => ReaderPurpose switch
    {
        "ENTRY" => "Entry",
        "EXIT" => "Exit",
        "EMPLOYEE_REGISTRATION" => "Employee Registration",
        "ENTRY_EXIT" => "Entry / Exit",
        _ => ReaderPurpose
    };

    public string PiRelayDisplay =>
        PiRelayEnabled
            ? $"On · {(string.IsNullOrWhiteSpace(PiHost) ? "no host" : PiHost)} · {RelayDurationSeconds}s"
            : "Off";

    public string PiStatusDisplay =>
        !PiRelayEnabled
            ? "—"
            : IsPiOnline
                ? "Online"
                : "Offline";

    public string DisplayLabel =>
        $"{ReaderName}  ·  {IpAddress}:{Port}";
}
