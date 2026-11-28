using DashboardService.Models;
using Npgsql;

namespace DashboardService.Services;

public class MonitoringService
{
    public const string AttentionType = "ATTENTION";
    public const string HalfTimeType = "HALF_TIME";
    public const string WarningType = "WARNING";
    public const string ViolationType = "VIOLATION";
    public const string ViolationRepeatType = "VIOLATION_REPEAT";
    public const string LegacyViolationType = "TIME_THRESHOLD";

    private readonly ConfigurationService _configurationService = new();
    private readonly AlertMessageService _alertMessageService = new();
    private readonly ChamberService _chamberService = new();

    public async Task<List<Employee>> GetMembersInsideAsync(MemberFilter filter)
    {
        var settings = _configurationService.GetAlertSettings();
        var members = new List<Employee>();

        await using var connection = new NpgsqlConnection(_configurationService.GetConnectionString());

        await connection.OpenAsync();

        string condition = filter switch
        {
            MemberFilter.Current => "WHERE t.status = 'OPEN' AND t.exit_time IS NULL",

            MemberFilter.Violated => "WHERE t.violation = TRUE",

            _ => throw new ArgumentOutOfRangeException(nameof(filter))
        };

        string sql = $@"
        SELECT
            t.id,
            t.employee_id,
            t.employee_name,
            COALESCE(t.card_uid, ''),
            COALESCE(c.chamber_name, ''),
            t.entry_time,
            t.exit_time,
            t.duration,
            t.alert_triggered,
            t.last_announcement_at,
            c.time_threshold,
            t.chamber_id
        FROM public.rfid_transactions t
            LEFT JOIN public.master_chambers c
            ON c.chamber_id = t.chamber_id
        {condition}
        ORDER BY t.entry_time;
    ";

        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();

        while (await reader.ReadAsync())
        {
            members.Add(new Employee
            {
                TransactionId = reader.GetInt64(0),
                EmployeeId = reader.GetInt64(1),
                EmployeeName = reader.GetString(2),
                CardUid = reader.GetString(3),
                ChamberName = reader.GetString(4),
                EntryTime = reader.GetDateTime(5),
                ExitTime = reader.IsDBNull(6) ? null : reader.GetDateTime(6),
                Duration = reader.IsDBNull(7) ? null : reader.GetFieldValue<TimeSpan>(7),
                AlertTriggered = reader.GetBoolean(8),
                LastAnnouncementAt = reader.IsDBNull(9) ? null : reader.GetDateTime(9),
                TimeThresholdMinutes = ResolveChamberTimeThreshold(reader.IsDBNull(10)? null : reader.GetInt32(10), settings.AfterMinutes),
                AttentionMinutes = settings.AttentionMinutes,
                WarningRemainingMinutes = settings.WarningRemainingMinutes,
                ChamberId = reader.IsDBNull(11) ? 0 : reader.GetInt64(11)
            });
        }

        await reader.CloseAsync();

        if (members.Count == 0)
        {
            return members;
        }

        var announcedTypes =
            await GetAnnouncementTypesAsync(
                connection,
                members.Select(x => x.TransactionId).ToList());

        var announcementCounts =
            await GetAnnouncementCountsAsync(
                connection,
                members.Select(x => x.TransactionId).ToList());

        var rulesByChamber = await _chamberService.GetRulesByChamberIdsAsync(
            members.Select(x => x.ChamberId).Where(id => id > 0).Distinct().ToList());

        foreach (var member in members)
        {
            if (announcedTypes.TryGetValue(
                member.TransactionId,
                out var types))
            {
                member.AnnouncedTypes = types;
            }

            if (announcementCounts.TryGetValue(member.TransactionId, out var counts))
            {
                member.AnnouncementCounts = counts;
            }

            ApplyChamberAlertRules(member, rulesByChamber);
        }

        return members;
    }

    public async Task<List<ChamberDashboard>> GetChamberOccupancyAsync()
    {
        var chambers = new List<ChamberDashboard>();
        await using var connection = new NpgsqlConnection(_configurationService.GetConnectionString());
        await connection.OpenAsync();

        const string sql = @"
            SELECT
                c.chamber_id,
                c.chamber_code,
                c.chamber_name,
                COALESCE(c.member_threshold, 0),
                COUNT(t.id) FILTER (
                    WHERE t.status = 'OPEN' AND t.exit_time IS NULL
                ) AS member_count
            FROM public.master_chambers c
            LEFT JOIN public.rfid_transactions t
                ON t.chamber_id = c.chamber_id
            WHERE c.is_active = TRUE
            GROUP BY
                c.chamber_id,
                c.chamber_code,
                c.chamber_name,
                c.member_threshold
            ORDER BY c.chamber_id;
        ";

        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();

        while (await reader.ReadAsync())
        {
            chambers.Add(new ChamberDashboard
            {
                ChamberId = reader.GetInt64(0),
                ChamberCode = reader.GetString(1),
                ChamberName = reader.GetString(2),
                MemberThreshold = reader.GetInt32(3),
                MemberCount = Convert.ToInt32(reader.GetInt64(4))
            });
        }

        return chambers;
    }

    public async Task<List<AnnouncementRequest>> GetUnplayedAnnouncementsAsync()
    {
        var announcements = new List<AnnouncementRequest>();

        await using var connection = new NpgsqlConnection(_configurationService.GetConnectionString());
        await connection.OpenAsync();

        const string sql = @"
            SELECT
                a.alert_id,
                a.announcement_message,
                a.rfid_transaction_id,
                a.alert_type,
                t.employee_name,
                COALESCE(c.chamber_name, '')
            FROM public.rfid_transaction_alerts a
            INNER JOIN public.rfid_transactions t
                ON t.id = a.rfid_transaction_id
            LEFT JOIN public.master_chambers c
                ON c.chamber_id = t.chamber_id
            WHERE a.announcement_played = FALSE
              AND t.status = 'OPEN'
              AND t.exit_time IS NULL
            ORDER BY a.created_at;
        ";

        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();

        while (await reader.ReadAsync())
        {
            string alertType = reader.GetString(3);
            var employee = new Employee
            {
                TransactionId = reader.GetInt64(2),
                EmployeeName = reader.GetString(4),
                ChamberName = reader.GetString(5),
                TimeThresholdMinutes = _configurationService.GetAlertSettings().AfterMinutes,
                AttentionMinutes = _configurationService.GetAlertSettings().AttentionMinutes,
                WarningRemainingMinutes = _configurationService.GetAlertSettings().WarningRemainingMinutes
            };

            AnnouncementRequest? announcement = await BuildAnnouncementRequestAsync(
                alertType,
                employee,
                reader.GetInt64(0),
                reader.GetString(1));

            if (announcement != null)
            {
                announcements.Add(announcement);
            }
        }

        return announcements;
    }

    public async Task MarkAnnouncementPlayedAsync(long alertId)
    {
        await using var connection = new NpgsqlConnection(_configurationService.GetConnectionString());
        await connection.OpenAsync();

        const string sql = @"
            UPDATE public.rfid_transaction_alerts
            SET announcement_played = TRUE
            WHERE alert_id = @alertId
              AND announcement_played = FALSE;
        ";

        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("alertId", alertId);
        await command.ExecuteNonQueryAsync();
    }

    public async Task<AnnouncementRequest?> TryCreateDueAnnouncementAsync(Employee employee)
    {
        if (employee.TransactionId <= 0)
        {
            return null;
        }

        var settings = _configurationService.GetAlertSettings();
        double elapsedMinutes = (DateTime.Now - employee.EntryTime).TotalMinutes;
        int allowedMinutes = employee.TimeThresholdMinutes > 0
            ? employee.TimeThresholdMinutes
            : settings.AfterMinutes;
        int warningLeadMinutes = employee.WarningRemainingMinutes > 0
            ? employee.WarningRemainingMinutes
            : 0;
        int violationAfterMinutes = Math.Max(0, employee.ViolationAfterMinutes);
        int warningAtMinutes = allowedMinutes - warningLeadMinutes;
        int violationAtMinutes = allowedMinutes + violationAfterMinutes;

        if (elapsedMinutes >= violationAtMinutes)
        {
            if (!employee.ViolationAudioEnabled)
            {
                return null;
            }

            int played = employee.GetAnnouncementCount(ViolationType, ViolationRepeatType, LegacyViolationType);
            if (!ChamberAlertRule.IsContinue(employee.ViolationMaxPlayCount) &&
                played >= employee.ViolationMaxPlayCount)
            {
                return null;
            }

            if (played == 0)
            {
                return await CreateAnnouncementAsync(
                    employee,
                    ViolationType,
                    markViolation: true,
                    customMessage: employee.ViolationMessage,
                    ruleId: employee.ViolationRuleId);
            }

            int repeatAfterMinutes = employee.ViolationRepeatAfterMinutes > 0
                ? employee.ViolationRepeatAfterMinutes
                : settings.RepeatAfterViolationMinutes;
            bool repeatDue =
                !employee.LastAnnouncementAt.HasValue ||
                DateTime.Now - employee.LastAnnouncementAt.Value >=
                    TimeSpan.FromMinutes(repeatAfterMinutes);

            if (repeatDue)
            {
                return await CreateAnnouncementAsync(
                    employee,
                    ViolationRepeatType,
                    markViolation: true,
                    customMessage: employee.ViolationMessage,
                    ruleId: employee.ViolationRuleId);
            }

            return null;
        }

        if (warningLeadMinutes > 0
            && allowedMinutes > warningLeadMinutes
            && elapsedMinutes >= warningAtMinutes)
        {
            if (!employee.WarningAudioEnabled)
            {
                return null;
            }

            int played = employee.GetAnnouncementCount(WarningType);
            if (played >= Math.Max(1, employee.WarningMaxPlayCount))
            {
                return null;
            }

            if (played == 0)
            {
                return await CreateAnnouncementAsync(
                    employee,
                    WarningType,
                    markViolation: false,
                    customMessage: employee.WarningMessage,
                    ruleId: employee.WarningRuleId);
            }

            bool repeatDue =
                !employee.LastAnnouncementAt.HasValue ||
                DateTime.Now - employee.LastAnnouncementAt.Value >=
                    TimeSpan.FromMinutes(settings.RepeatAfterViolationMinutes);

            if (repeatDue)
            {
                return await CreateAnnouncementAsync(
                    employee,
                    WarningType,
                    markViolation: false,
                    customMessage: employee.WarningMessage,
                    ruleId: employee.WarningRuleId);
            }
        }

        if (employee.HalfTimeMinutes > 0
            && elapsedMinutes >= employee.HalfTimeMinutes)
        {
            if (!employee.HalfTimeAudioEnabled)
            {
                return null;
            }

            int played = employee.GetAnnouncementCount(HalfTimeType, AttentionType);
            if (played >= Math.Max(1, employee.HalfTimeMaxPlayCount))
            {
                return null;
            }

            if (played == 0)
            {
                return await CreateAnnouncementAsync(
                    employee,
                    HalfTimeType,
                    markViolation: false,
                    customMessage: employee.HalfTimeMessage,
                    ruleId: employee.HalfTimeRuleId);
            }

            bool repeatDue =
                !employee.LastAnnouncementAt.HasValue ||
                DateTime.Now - employee.LastAnnouncementAt.Value >=
                    TimeSpan.FromMinutes(settings.RepeatAfterViolationMinutes);

            if (repeatDue)
            {
                return await CreateAnnouncementAsync(
                    employee,
                    HalfTimeType,
                    markViolation: false,
                    customMessage: employee.HalfTimeMessage,
                    ruleId: employee.HalfTimeRuleId);
            }
        }

        return null;
    }

    private static int ResolveChamberTimeThreshold(int? chamberMinutes, int fallbackMinutes)
    {
        if (chamberMinutes is > 0)
        {
            return chamberMinutes.Value;
        }

        return fallbackMinutes > 0 ? fallbackMinutes : 60;
    }

    private async Task<Dictionary<long, HashSet<string>>> GetAnnouncementTypesAsync(NpgsqlConnection connection,List<long> transactionIds)
    {
        var result = new Dictionary<long, HashSet<string>>();

        const string sql = @"
            SELECT rfid_transaction_id, alert_type
            FROM public.rfid_transaction_alerts
            WHERE rfid_transaction_id = ANY(@ids);
        ";

        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("ids", transactionIds.ToArray());

        await using var reader = await command.ExecuteReaderAsync();

        while (await reader.ReadAsync())
        {
            long id = reader.GetInt64(0);
            string type = reader.GetString(1);

            if (!result.TryGetValue(id, out var types))
            {
                types = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                result[id] = types;
            }

            types.Add(type);
        }

        return result;
    }

    private async Task<Dictionary<long, Dictionary<string, int>>> GetAnnouncementCountsAsync(
        NpgsqlConnection connection,
        List<long> transactionIds)
    {
        var result = new Dictionary<long, Dictionary<string, int>>();
        if (transactionIds.Count == 0)
        {
            return result;
        }

        const string sql = @"
            SELECT rfid_transaction_id, alert_type, COUNT(*)::int
            FROM public.rfid_transaction_alerts
            WHERE rfid_transaction_id = ANY(@ids)
            GROUP BY rfid_transaction_id, alert_type;
        ";

        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("ids", transactionIds.ToArray());
        await using var reader = await command.ExecuteReaderAsync();

        while (await reader.ReadAsync())
        {
            long id = reader.GetInt64(0);
            string type = reader.GetString(1);
            int count = reader.GetInt32(2);

            if (!result.TryGetValue(id, out var counts))
            {
                counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                result[id] = counts;
            }

            counts[type] = count;
        }

        return result;
    }

    private static void ApplyChamberAlertRules(
        Employee employee,
        Dictionary<long, List<ChamberAlertRule>> rulesByChamber)
    {
        if (employee.ChamberId <= 0
            || !rulesByChamber.TryGetValue(employee.ChamberId, out var rules))
        {
            return;
        }

        var warning = rules.FirstOrDefault(r =>
            r.IsActive && r.AlertType.Equals(ChamberService.WarningAlertType, StringComparison.OrdinalIgnoreCase));
        var violation = rules.FirstOrDefault(r =>
            r.IsActive && r.AlertType.Equals(ChamberService.ViolationAlertType, StringComparison.OrdinalIgnoreCase));
        var halfTime = rules.FirstOrDefault(r =>
            r.IsActive && r.AlertType.Equals(ChamberService.HalfTimeAlertType, StringComparison.OrdinalIgnoreCase));

        if (warning != null)
        {
            employee.WarningRemainingMinutes = warning.AlertTimeMinutes;
            employee.WarningAudioEnabled = warning.IsAnnouncementEnabled;
            employee.WarningMaxPlayCount = Math.Max(1, warning.MaxPlayCount);
            employee.WarningMessage = warning.AnnouncementMessage;
            employee.WarningRuleId = warning.RuleId;
        }

        if (violation != null)
        {
            employee.ViolationAfterMinutes = violation.AlertTimeMinutes;
            employee.ViolationAudioEnabled = violation.IsAnnouncementEnabled;
            employee.ViolationMaxPlayCount = Math.Max(0, violation.MaxPlayCount);
            employee.ViolationMessage = violation.AnnouncementMessage;
            employee.ViolationRuleId = violation.RuleId;
            employee.ViolationRepeatAfterMinutes = violation.RepeatAfterMinutes > 0
                ? violation.RepeatAfterMinutes
                : 5;
        }
        else
        {
            employee.ViolationAfterMinutes = 0;
        }

        if (halfTime != null)
        {
            employee.HalfTimeMinutes = Math.Max(0, halfTime.AlertTimeMinutes);
            employee.HalfTimeAudioEnabled = halfTime.IsAnnouncementEnabled;
            employee.HalfTimeMaxPlayCount = Math.Max(1, halfTime.MaxPlayCount);
            employee.HalfTimeMessage = halfTime.AnnouncementMessage;
            employee.HalfTimeRuleId = halfTime.RuleId;
            employee.AttentionMinutes = employee.HalfTimeMinutes;
        }
    }

    private async Task<long> SaveAnnouncementAsync(
        Employee employee,
        string alertType,
        string message,
        bool markViolation,
        long? ruleId)
    {
        await using var connection = new NpgsqlConnection(_configurationService.GetConnectionString());
        await connection.OpenAsync();
        await using var dbTransaction = await connection.BeginTransactionAsync();

        const string insertSql = @"
            INSERT INTO public.rfid_transaction_alerts
            (
                rfid_transaction_id,
                rule_id,
                alert_type,
                announcement_message,
                announcement_played
            )
            VALUES
            (
                @id,
                @ruleId,
                @alertType,
                @message,
                FALSE
            )
            RETURNING alert_id;
        ";

        await using var insertCommand = new NpgsqlCommand(insertSql, connection, dbTransaction);
        insertCommand.Parameters.AddWithValue("id", employee.TransactionId);
        insertCommand.Parameters.AddWithValue("ruleId", (object?)ruleId ?? DBNull.Value);
        insertCommand.Parameters.AddWithValue("alertType", alertType);
        insertCommand.Parameters.AddWithValue("message", message);
        long alertId = Convert.ToInt64(await insertCommand.ExecuteScalarAsync());

        const string updateSql = @"
            UPDATE public.rfid_transactions
            SET
                last_announcement_at = NOW(),
                updated_at = NOW(),
                alert_triggered = CASE WHEN @markViolation THEN TRUE ELSE alert_triggered END,
                alert_triggered_at = CASE
                    WHEN @markViolation AND alert_triggered = FALSE THEN NOW()
                    ELSE alert_triggered_at
                END,
                violation = CASE WHEN @markViolation THEN TRUE ELSE violation END,
                violation_marked_at = CASE
                    WHEN @markViolation AND COALESCE(violation, FALSE) = FALSE THEN NOW()
                    ELSE violation_marked_at
                END
            WHERE id = @id;
        ";

        await using var updateCommand = new NpgsqlCommand(updateSql, connection, dbTransaction);
        updateCommand.Parameters.AddWithValue("id", employee.TransactionId);
        updateCommand.Parameters.AddWithValue("markViolation", markViolation);
        await updateCommand.ExecuteNonQueryAsync();

        await dbTransaction.CommitAsync();

        employee.AnnouncedTypes.Add(alertType);
        employee.LastAnnouncementAt = DateTime.Now;
        employee.AnnouncementCounts.TryGetValue(alertType, out int existingCount);
        employee.AnnouncementCounts[alertType] = existingCount + 1;
        if (markViolation)
        {
            employee.AlertTriggered = true;
        }

        return alertId;
    }

    public static string FormatMessage(string template, Employee employee, AlertSettings settings)
    {
        return template
            .Replace("{EmployeeName}", employee.EmployeeName, StringComparison.OrdinalIgnoreCase)
            .Replace("$employeename", employee.EmployeeName, StringComparison.OrdinalIgnoreCase)
            .Replace("{ChamberName}", employee.ChamberName, StringComparison.OrdinalIgnoreCase)
            .Replace("{AttentionMinutes}", settings.AttentionMinutes.ToString())
            .Replace("{HalfTimeMinutes}", employee.HalfTimeMinutes.ToString())
            .Replace("{WarningRemainingMinutes}", settings.WarningRemainingMinutes.ToString())
            .Replace(
                "{AfterMinutes}",
                (employee.TimeThresholdMinutes > 0
                    ? employee.TimeThresholdMinutes
                    : settings.AfterMinutes).ToString());
    }

    public static string FormatSensorMessage(string template, string parameter, string chamberName)
    {
        return template
            .Replace("{Parameter}", parameter, StringComparison.OrdinalIgnoreCase)
            .Replace("{ChamberName}", chamberName, StringComparison.OrdinalIgnoreCase);
    }

    public async Task<AnnouncementRequest?> BuildLiveAnnouncementAsync(Employee employee, string alertType)
    {
        var (primaryMessage, secondaryMessage) = await ResolveEmployeeMessagesAsync(
            employee,
            alertType,
            string.Equals(alertType, WarningType, StringComparison.OrdinalIgnoreCase)
                ? employee.WarningMessage
                : employee.ViolationMessage);

        if (string.IsNullOrWhiteSpace(primaryMessage))
        {
            return null;
        }

        return new AnnouncementRequest
        {
            AlertId = 0,
            AlertType = alertType,
            Message = primaryMessage,
            SecondaryMessage = secondaryMessage,
            MessageCulture = AlertMessageService.CultureEnglishIndia,
            SecondaryCulture = AlertMessageService.CultureBengaliIndia,
            TransactionId = employee.TransactionId
        };
    }

    private async Task<AnnouncementRequest?> CreateAnnouncementAsync(
        Employee employee,
        string alertType,
        bool markViolation,
        string? customMessage = null,
        long? ruleId = null)
    {
        var (primaryMessage, secondaryMessage) = await ResolveEmployeeMessagesAsync(
            employee,
            alertType,
            customMessage);

        if (string.IsNullOrWhiteSpace(primaryMessage))
        {
            return null;
        }

        long alertId = await SaveAnnouncementAsync(
            employee,
            alertType,
            primaryMessage,
            markViolation,
            ruleId);

        return new AnnouncementRequest
        {
            AlertId = alertId,
            AlertType = alertType,
            Message = primaryMessage,
            SecondaryMessage = secondaryMessage,
            MessageCulture = AlertMessageService.CultureEnglishIndia,
            SecondaryCulture = AlertMessageService.CultureBengaliIndia,
            TransactionId = employee.TransactionId
        };
    }

    private async Task<(string Primary, string? Secondary)> ResolveEmployeeMessagesAsync(
        Employee employee,
        string alertType,
        string? customMessage)
    {
        var settings = _configurationService.GetAlertSettings();
        string primaryTemplate = customMessage?.Trim() ?? string.Empty;
        var templates = await _alertMessageService.GetTemplatesAsync(
            AlertMessageService.CategoryEmployee,
            alertType);

        if (string.IsNullOrWhiteSpace(primaryTemplate))
        {
            if (!templates.TryGetValue(AlertMessageService.CultureEnglishIndia, out string? dbTemplate) ||
                string.IsNullOrWhiteSpace(dbTemplate))
            {
                primaryTemplate = alertType.ToUpperInvariant() switch
                {
                    AttentionType => settings.AttentionMessage,
                    HalfTimeType => settings.AttentionMessage,
                    WarningType => settings.WarningMessage,
                    ViolationType => settings.ViolationMessage,
                    ViolationRepeatType => settings.ViolationRepeatMessage,
                    _ => string.Empty
                };
            }
            else
            {
                primaryTemplate = dbTemplate;
            }
        }

        if (string.IsNullOrWhiteSpace(primaryTemplate))
        {
            return (string.Empty, null);
        }

        string primaryMessage = FormatMessage(primaryTemplate, employee, settings);
        string? secondaryMessage = null;
        if (string.IsNullOrWhiteSpace(customMessage) &&
            templates.TryGetValue(AlertMessageService.CultureBengaliIndia, out string? secondaryTemplate) &&
            !string.IsNullOrWhiteSpace(secondaryTemplate))
        {
            secondaryMessage = FormatMessage(secondaryTemplate, employee, settings);
        }

        return (primaryMessage, secondaryMessage);
    }

    private async Task<AnnouncementRequest?> BuildAnnouncementRequestAsync(
        string alertType,
        Employee employee,
        long alertId,
        string primaryMessage)
    {
        var settings = _configurationService.GetAlertSettings();
        var templates = await _alertMessageService.GetTemplatesAsync(
            AlertMessageService.CategoryEmployee,
            alertType);

        string? secondaryMessage = null;
        if (templates.TryGetValue(AlertMessageService.CultureBengaliIndia, out string? secondaryTemplate) &&
            !string.IsNullOrWhiteSpace(secondaryTemplate))
        {
            secondaryMessage = FormatMessage(secondaryTemplate, employee, settings);
        }

        return new AnnouncementRequest
        {
            AlertId = alertId,
            AlertType = alertType,
            Message = primaryMessage,
            SecondaryMessage = secondaryMessage,
            MessageCulture = AlertMessageService.CultureEnglishIndia,
            SecondaryCulture = AlertMessageService.CultureBengaliIndia,
            TransactionId = employee.TransactionId
        };
    }

    //Payal
    public async Task<SensorReading?> GetCurrentSensorReadingAsync(long chamberId)
    {
        await using var connection =
            new NpgsqlConnection(
                _configurationService.GetConnectionString());

        await connection.OpenAsync();

        const string sql = @"
        SELECT
            chamber_id,
            temperature,
            temperature_read_at,
            humidity,
            humidity_read_at,
            co,
            co_read_at,
            co2,
            co2_read_at,
            o2,
            o2_read_at,
            updated_at
        FROM public.sensor_current_readings
        WHERE chamber_id = @chamber_id
        LIMIT 1;
    ";

        await using var command =
            new NpgsqlCommand(sql, connection);

        command.Parameters.AddWithValue(
            "chamber_id",
            chamberId);

        await using var reader =
            await command.ExecuteReaderAsync();

        if (!await reader.ReadAsync())
        {
            return null;
        }

        return MapCurrentSensorReading(reader);
    }
   
    public async Task<List<SensorViolation>> GetActiveSensorViolationsAsync(long chamberId)
    {
        await using var connection =
            new NpgsqlConnection(_configurationService.GetConnectionString());

        await connection.OpenAsync();

        const string sql = @"
        SELECT
            sensor_violations_id,
            chamber_id,
            sensor_model,
            sensor_type,
            parameter,
            unit,
            creation_severity,
            final_severity,
            threshold_type,
            threshold_value,
            actual_value_at_start,
            started_at,
            ended_at,
            duration_seconds,
            status,
            last_announced_at,
            last_announced_severity
        FROM public.sensor_violations
        WHERE chamber_id = @chamber_id
          AND status IN ('WARNING', 'CRITICAL')
          AND ended_at IS NULL
        ORDER BY started_at DESC;
    ";

        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("chamber_id", chamberId);

        await using var reader = await command.ExecuteReaderAsync();

        var violations = new List<SensorViolation>();

        while (await reader.ReadAsync())
        {
            violations.Add(new SensorViolation
            {
                SensorViolationsId = reader.GetInt64(0),
                ChamberId = reader.GetInt64(1),
                SensorModel = reader.GetString(2),
                SensorType = reader.GetString(3),
                Parameter = reader.GetString(4),
                Unit = reader.IsDBNull(5) ? null : reader.GetString(5),
                CreationSeverity = reader.IsDBNull(6) ? null : reader.GetString(6),
                FinalSeverity = reader.IsDBNull(7) ? null : reader.GetString(7),
                ThresholdType = reader.GetString(8),
                ThresholdValue = reader.GetDecimal(9),
                ActualValueAtStart = reader.GetDecimal(10),
                StartedAt = reader.GetDateTime(11),
                EndedAt = reader.IsDBNull(12) ? null : reader.GetDateTime(12),
                DurationSeconds = reader.IsDBNull(13) ? null : reader.GetInt64(13),
                Status = reader.GetString(14),
                LastAnnouncedAt = reader.IsDBNull(15) ? null : reader.GetDateTime(15),
                LastAnnouncedSeverity = reader.IsDBNull(16) ? null : reader.GetString(16)
            });
        }

        await reader.CloseAsync();

        if (violations.Count == 0)
        {
            return violations;
        }

        await RefreshOpenViolationSeveritiesAsync(connection, chamberId, violations);
        return violations;
    }

    private async Task RefreshOpenViolationSeveritiesAsync(
        NpgsqlConnection connection,
        long chamberId,
        List<SensorViolation> violations)
    {
        var thresholds = await LoadThresholdLookupAsync(connection);
        SensorReading? latest = await LoadCurrentReadingAsync(connection, chamberId);

        foreach (var violation in violations)
        {
            try
            {
                decimal actual = ResolveCurrentValue(violation, latest) ?? violation.ActualValueAtStart;

                string? evaluated = EvaluateSeverity(
                    violation.Parameter,
                    violation.ThresholdType,
                    actual,
                    thresholds,
                    out decimal? breachedLimit);

                // Prefer freshly evaluated severity; otherwise keep the strongest known severity.
                string effective = PickStrongestSeverity(
                    evaluated,
                    violation.FinalSeverity,
                    violation.CreationSeverity,
                    violation.Status) ?? violation.Status;

                effective = effective.ToUpperInvariant();

                bool statusChanged =
                    !effective.Equals(violation.Status, StringComparison.OrdinalIgnoreCase);
                bool thresholdChanged =
                    breachedLimit.HasValue &&
                    breachedLimit.Value != violation.ThresholdValue;

                if (statusChanged || thresholdChanged)
                {
                    await using var update = new NpgsqlCommand(@"
                        UPDATE public.sensor_violations
                        SET status = @status,
                            final_severity = @status,
                            threshold_value = COALESCE(@threshold_value, threshold_value),
                            updated_at = NOW()
                        WHERE sensor_violations_id = @id
                          AND ended_at IS NULL;", connection);

                    update.Parameters.AddWithValue("status", effective);
                    var thresholdParam = update.Parameters.Add("threshold_value", NpgsqlTypes.NpgsqlDbType.Numeric);
                    thresholdParam.Value = breachedLimit.HasValue
                        ? breachedLimit.Value
                        : DBNull.Value;
                    update.Parameters.AddWithValue("id", violation.SensorViolationsId);
                    await update.ExecuteNonQueryAsync();
                }

                violation.Status = effective;
                violation.FinalSeverity = effective;
                if (breachedLimit.HasValue)
                {
                    violation.ThresholdValue = breachedLimit.Value;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"Failed to refresh severity for {violation.Parameter}: {ex.Message}");
            }
        }
    }

    private static async Task<Dictionary<string, ThresholdLimits>> LoadThresholdLookupAsync(
        NpgsqlConnection connection)
    {
        var map = new Dictionary<string, ThresholdLimits>(StringComparer.OrdinalIgnoreCase);

        const string sql = @"
            SELECT parameter, warning_low, warning_high, critical_low, critical_high
            FROM public.sensor_thresholds
            WHERE is_active = TRUE AND enabled = TRUE;";

        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();

        while (await reader.ReadAsync())
        {
            map[reader.GetString(0)] = new ThresholdLimits(
                WarningLow: reader.IsDBNull(1) ? null : reader.GetDecimal(1),
                WarningHigh: reader.IsDBNull(2) ? null : reader.GetDecimal(2),
                CriticalLow: reader.IsDBNull(3) ? null : reader.GetDecimal(3),
                CriticalHigh: reader.IsDBNull(4) ? null : reader.GetDecimal(4));
        }

        return map;
    }

    private static async Task<SensorReading?> LoadCurrentReadingAsync(
        NpgsqlConnection connection,
        long chamberId)
    {
        const string sql = @"
            SELECT
                chamber_id,
                temperature,
                temperature_read_at,
                humidity,
                humidity_read_at,
                co,
                co_read_at,
                co2,
                co2_read_at,
                o2,
                o2_read_at,
                updated_at
            FROM public.sensor_current_readings
            WHERE chamber_id = @chamber_id
            LIMIT 1;";

        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("chamber_id", chamberId);
        await using var reader = await command.ExecuteReaderAsync();

        if (!await reader.ReadAsync())
        {
            return null;
        }

        return MapCurrentSensorReading(reader);
    }

    private static SensorReading MapCurrentSensorReading(NpgsqlDataReader reader)
    {
        DateTime updatedAt = reader.GetDateTime(11);

        return new SensorReading
        {
            ChamberId = reader.GetInt64(0),
            Temperature = reader.IsDBNull(1) ? null : reader.GetDecimal(1),
            TemperatureReadAt = reader.IsDBNull(2) ? null : reader.GetDateTime(2),
            Humidity = reader.IsDBNull(3) ? null : reader.GetDecimal(3),
            HumidityReadAt = reader.IsDBNull(4) ? null : reader.GetDateTime(4),
            CO = reader.IsDBNull(5) ? null : reader.GetDecimal(5),
            CoReadAt = reader.IsDBNull(6) ? null : reader.GetDateTime(6),
            CO2 = reader.IsDBNull(7) ? null : reader.GetDecimal(7),
            Co2ReadAt = reader.IsDBNull(8) ? null : reader.GetDateTime(8),
            O2 = reader.IsDBNull(9) ? null : reader.GetDecimal(9),
            O2ReadAt = reader.IsDBNull(10) ? null : reader.GetDateTime(10),
            UpdatedAt = updatedAt,
            RecordedAt = updatedAt
        };
    }

    private static decimal? ResolveCurrentValue(SensorViolation violation, SensorReading? reading)
    {
        if (reading == null)
        {
            return null;
        }

        return violation.Parameter.ToUpperInvariant() switch
        {
            "TEMPERATURE" => reading.Temperature,
            "HUMIDITY" => reading.Humidity,
            "CO" => reading.CO,
            "CO2" => reading.CO2,
            "O2" or "OXYGEN" => reading.O2,
            _ => null
        };
    }

    private static string? EvaluateSeverity(
        string parameter,
        string thresholdType,
        decimal actual,
        IReadOnlyDictionary<string, ThresholdLimits> thresholds,
        out decimal? breachedLimit)
    {
        breachedLimit = null;

        if (!thresholds.TryGetValue(parameter, out ThresholdLimits? limits))
        {
            return null;
        }

        bool isLow =
            thresholdType.Equals("LOW", StringComparison.OrdinalIgnoreCase) ||
            parameter.Equals("O2", StringComparison.OrdinalIgnoreCase) ||
            parameter.Equals("Oxygen", StringComparison.OrdinalIgnoreCase);

        if (isLow)
        {
            if (limits.CriticalLow.HasValue && actual <= limits.CriticalLow.Value)
            {
                breachedLimit = limits.CriticalLow;
                return "CRITICAL";
            }

            if (limits.WarningLow.HasValue && actual <= limits.WarningLow.Value)
            {
                breachedLimit = limits.WarningLow;
                return "WARNING";
            }

            return null;
        }

        if (limits.CriticalHigh.HasValue && actual >= limits.CriticalHigh.Value)
        {
            breachedLimit = limits.CriticalHigh;
            return "CRITICAL";
        }

        if (limits.WarningHigh.HasValue && actual >= limits.WarningHigh.Value)
        {
            breachedLimit = limits.WarningHigh;
            return "WARNING";
        }

        return null;
    }

    private static string? PickStrongestSeverity(params string?[] values)
    {
        string? best = null;
        int bestRank = -1;

        foreach (string? value in values)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            int rank = value.ToUpperInvariant() switch
            {
                "CRITICAL" => 2,
                "WARNING" => 1,
                _ => 0
            };

            if (rank > bestRank)
            {
                bestRank = rank;
                best = value.ToUpperInvariant();
            }
        }

        return best;
    }

    private sealed record ThresholdLimits(
        decimal? WarningLow,
        decimal? WarningHigh,
        decimal? CriticalLow,
        decimal? CriticalHigh);

    public async Task ClearSensorAnnouncementMarksAsync(long chamberId)
    {
        await using var connection =
            new NpgsqlConnection(_configurationService.GetConnectionString());
        await connection.OpenAsync();

        const string sql = @"
            UPDATE public.sensor_violations
            SET last_announced_at = NULL,
                last_announced_severity = NULL,
                updated_at = NOW()
            WHERE chamber_id = @chamber_id
              AND ended_at IS NULL
              AND status IN ('WARNING', 'CRITICAL');
        ";

        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("chamber_id", chamberId);
        await command.ExecuteNonQueryAsync();
    }

    public async Task MarkSensorViolationAnnouncedAsync(long sensorViolationId,string severity)
    {
        await using var connection =
            new NpgsqlConnection(
                _configurationService.GetConnectionString());

        await connection.OpenAsync();

        const string sql = @"
        UPDATE public.sensor_violations
        SET
            last_announced_at = now(),
            last_announced_severity = @severity
        WHERE sensor_violations_id = @sensor_violation_id;
    ";

        await using var command =
            new NpgsqlCommand(sql, connection);

        command.Parameters.AddWithValue(
            "sensor_violation_id",
            sensorViolationId);

        command.Parameters.AddWithValue(
            "severity",
            severity);

        await command.ExecuteNonQueryAsync();
    }

}

public enum MemberFilter
{
    Current,
    Violated
}
