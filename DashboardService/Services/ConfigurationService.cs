using System.IO;
using DashboardService.Models;
using Microsoft.Extensions.Configuration;

namespace DashboardService.Services;

public class ConfigurationService
{
    private readonly IConfiguration _configuration;

    public ConfigurationService()
    {
        _configuration = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: false, reloadOnChange: true)
            .Build();
    }

    public string GetConnectionString()
    {
        return _configuration.GetConnectionString("PostgreSqlConnection")
            ?? throw new Exception("PostgreSQL connection string is missing.");
    }

    public string GetRfidServiceBaseUrl()
    {
        string? value = _configuration["RfidService:BaseUrl"];
        return string.IsNullOrWhiteSpace(value)
            ? "http://localhost:64312"
            : value.Trim().TrimEnd('/');
    }

    public string GetSensorServiceBaseUrl()
    {
        string? value = _configuration["SensorService:BaseUrl"];
        return string.IsNullOrWhiteSpace(value)
            ? "http://localhost:64314"
            : value.Trim().TrimEnd('/');
    }

    public string GetCameraServiceBaseUrl()
    {
        string? value = _configuration["CameraService:BaseUrl"];
        return string.IsNullOrWhiteSpace(value)
            ? "http://localhost:64316"
            : value.Trim().TrimEnd('/');
    }

    /// <summary>Rows per page for DataGrid pagination (UiSettings:ListPageSize).</summary>
    public int GetListPageSize()
    {
        int value = ReadPositiveInt("UiSettings:ListPageSize", 20);
        return Math.Clamp(value, 5, 200);
    }

    /// <summary>Current / Violated members tables on the dashboard home page.</summary>
    public int GetDashboardMembersPageSize()
    {
        int value = ReadPositiveInt("UiSettings:DashboardMembersPageSize", 3);
        return Math.Clamp(value, 3, 20);
    }

    /// <summary>Show Pi Online/Offline in Device Status (and Readers grid).</summary>
    public bool GetShowPiStatus()
    {
        return ReadBool("UiSettings:ShowPiStatus", true);
    }

    /// <summary>Pi is Online if pi_last_seen_at is within this many seconds.</summary>
    public int GetPiOnlineWithinSeconds()
    {
        return Math.Clamp(ReadPositiveInt("UiSettings:PiOnlineWithinSeconds", 45), 10, 600);
    }

    public CameraLiveSettings GetCameraLiveSettings()
    {
        double confidence = 0.40;
        if (double.TryParse(_configuration["CameraLiveSettings:MinConfidence"], out double parsedConfidence))
        {
            confidence = Math.Clamp(parsedConfidence, 0.1, 0.95);
        }

        string modelPath = ReadMessage(
            "CameraLiveSettings:ModelPath",
            "Models/Vision/yolov5n.onnx");
        if (!Path.IsPathRooted(modelPath))
        {
            modelPath = Path.Combine(AppContext.BaseDirectory, modelPath);
        }

        return new CameraLiveSettings
        {
            MinConfidence = confidence,
            ZoneDividerPercent = ReadPositiveInt("CameraLiveSettings:ZoneDividerPercent", 50),
            RfidRefreshIntervalSeconds = ReadPositiveInt("CameraLiveSettings:RfidRefreshIntervalSeconds", 2),
            DetectEveryNFrames = ReadPositiveInt("CameraLiveSettings:DetectEveryNFrames", 2),
            InputSize = ReadPositiveInt("CameraLiveSettings:InputSize", 320),
            ModelPath = modelPath,
            UsePythonService = ReadBool("CameraLiveSettings:UsePythonService", true),
            ShowEntryExitStats = ReadBool("CameraLiveSettings:ShowEntryExitStats", true),
            BackgroundMonitoringEnabled = ReadBool("CameraLiveSettings:BackgroundMonitoringEnabled", true),
            VoiceEnabled = ReadBool("CameraLiveSettings:VoiceEnabled", true),
            MaxMonitoringCamerasPerChamber = Math.Clamp(
                ReadPositiveInt("CameraLiveSettings:MaxMonitoringCamerasPerChamber", 6),
                1,
                12),
            ShowPerMonitoringCameraCounts = ReadBool(
                "CameraLiveSettings:ShowPerMonitoringCameraCounts",
                true),
            ChamberOccupancyAggregation = NormalizeMonitoringAggregation(
                _configuration["CameraLiveSettings:ChamberOccupancyAggregation"])
        };
    }

    private static string NormalizeMonitoringAggregation(string? value)
    {
        if (string.Equals(value, "Max", StringComparison.OrdinalIgnoreCase))
        {
            return "Max";
        }

        if (string.Equals(value, "PerCamera", StringComparison.OrdinalIgnoreCase))
        {
            return "PerCamera";
        }

        return "Sum";
    }

    public AlertSettings GetAlertSettings()
    {
        return new AlertSettings
        {
            AfterMinutes = ReadPositiveInt("AlertSettings:AfterMinutes", 60),
            AttentionMinutes = ReadPositiveInt("AlertSettings:AttentionMinutes", 30),
            WarningRemainingMinutes = ReadPositiveInt("AlertSettings:WarningRemainingMinutes", 10),
            RepeatAfterViolationMinutes = ReadPositiveInt("AlertSettings:RepeatAfterViolationMinutes", 5),
            VoiceEnabled = ReadBool("AlertSettings:VoiceEnabled", true),
            VoiceCulture = ReadMessage("AlertSettings:VoiceCulture", "en-IN"),
            VoiceName = ReadMessage("AlertSettings:VoiceName", string.Empty),
            VoiceRate = ReadInt("AlertSettings:VoiceRate", -1),
            AttentionMessage = ReadMessage(
                "AlertSettings:Messages:Attention",
                "Attention {EmployeeName}. You have completed {AttentionMinutes} minutes inside the {ChamberName}."),
            WarningMessage = ReadMessage(
                "AlertSettings:Messages:Warning",
                "Warning {EmployeeName}. Only {WarningRemainingMinutes} minutes remain before your permitted duration expires."),
            ViolationMessage = ReadMessage(
                "AlertSettings:Messages:Violation",
                "Alert {EmployeeName}. Your permitted duration inside the {ChamberName} has expired. Please exit {ChamberName} immediately."),
            ViolationRepeatMessage = ReadMessage(
                "AlertSettings:Messages:ViolationRepeat",
                "Warning {EmployeeName}. You have exceeded the permitted duration inside the {ChamberName}. Please exit immediately.")
        };
    }

    public int GetAlertAfterMinutes()
    {
        return GetAlertSettings().AfterMinutes;
    }

    // Payal
    public SensorAlertSettings GetSensorAlertSettings()
    {
        return new SensorAlertSettings
        {
            VoiceEnabled = ReadBool("SensorAlertSettings:VoiceEnabled", true),
            RepeatAfterMinutes = ReadPositiveInt("SensorAlertSettings:RepeatAfterMinutes", 5),
            RepeatAfterSeconds = ReadPositiveInt("SensorAlertSettings:RepeatAfterSeconds", 0),
            SensorViolationDbCheckIntervalSeconds = ReadPositiveInt("SensorAlertSettings:SensorViolationDbCheckIntervalSeconds", 2),
            CheckLiveSensorReadingInterval = ReadPositiveInt("SensorAlertSettings:CheckLiveSensorReadingInterval", 1),
            EnglishVoiceCulture = ReadMessage("SensorAlertSettings:EnglishVoiceCulture", "en-IN"),
            BengaliVoiceCulture = ReadMessage("SensorAlertSettings:BengaliVoiceCulture", "bn-IN")
        };
    }

    private int ReadPositiveInt(string key, int fallback)
    {
        if (!int.TryParse(_configuration[key], out int value) || value <= 0)
        {
            return fallback;
        }

        return value;
    }

    private int ReadInt(string key, int fallback)
    {
        if (!int.TryParse(_configuration[key], out int value))
        {
            return fallback;
        }

        return value;
    }

    private bool ReadBool(string key, bool fallback)
    {
        string? value = _configuration[key];
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        if (bool.TryParse(value, out bool parsed))
        {
            return parsed;
        }

        return fallback;
    }

    private string ReadMessage(string key, string fallback)
    {
        string? value = _configuration[key];
        return string.IsNullOrWhiteSpace(value) ? fallback : value;
    }

    public string? ReadRawMessage(string key)
    {
        string? value = _configuration[key];
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
