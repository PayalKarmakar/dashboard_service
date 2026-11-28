namespace DashboardService.Models;

public sealed class DeviceStatusItem
{
    public string Name { get; set; } = string.Empty;

    public string Detail { get; set; } = string.Empty;

    public bool IsConnected { get; set; }

    public string StatusLabel => IsConnected ? "ON" : "OFF";

    /// <summary>When true, a compact Pi line is shown under this RFID device.</summary>
    public bool HasPiStatus { get; set; }

    public bool IsPiOnline { get; set; }

    public string PiDetail { get; set; } = string.Empty;

    public string PiStatusLabel => IsPiOnline ? "ON" : "OFF";

    public string PiLineText
    {
        get
        {
            if (!HasPiStatus)
            {
                return string.Empty;
            }

            string host = string.IsNullOrWhiteSpace(PiDetail) ? "relay" : PiDetail.Trim();
            return $"Pi · {host}";
        }
    }
}
