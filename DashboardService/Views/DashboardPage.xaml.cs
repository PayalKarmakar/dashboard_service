using DashboardService.Helpers;
using DashboardService.Models;
using DashboardService.Services;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using System.Windows.Threading;

namespace DashboardService.Views
{
    public partial class DashboardPage : Page
    {
        private readonly ListPager<Employee> _membersPager;

        private readonly ListPager<Employee> _violatedMembersPager;

        public ObservableCollection<Employee> ViolatedMembers { get; set; }

        public ObservableCollection<ChamberDashboard> Chambers { get; set; }

        public ObservableCollection<Employee> Employees { get; set; }

        public ObservableCollection<RfidReaderLiveStatus> ConnectedRfidReaders { get; set; }

        public ObservableCollection<RfidReaderLiveStatus> DisconnectedRfidReaders { get; set; }

        public ObservableCollection<SensorLiveStatus> ConnectedSensors { get; set; }

        public ObservableCollection<SensorLiveStatus> DisconnectedSensors { get; set; }

        public ObservableCollection<CameraAccessEventRow> CameraViolations { get; set; }

        public ObservableCollection<CameraLiveStatus> ConnectedCameras { get; set; }

        public ObservableCollection<CameraLiveStatus> DisconnectedCameras { get; set; }

        public ObservableCollection<DeviceStatusItem> DeviceStatusItems { get; set; }

        public ObservableCollection<RfidReader> PiRelayReaders { get; set; }

        public ObservableCollection<DashboardCameraPreview> DashboardCameraPreviews { get; set; }

        private readonly Dictionary<long, PreviewSessionBinding> _previewBindings = new();
        private readonly RfidReaderService _rfidReaderService = new();

        private readonly DispatcherTimer _countdownTimer;
        private readonly DispatcherTimer _refreshTimer;

        private readonly DispatcherTimer _currentMembersRefreshTimer;
        private bool _isRefreshingCurrentMembers;

        private readonly User _currentUser;
        private readonly MonitoringService _monitoringService = new();
        private readonly SystemLogStatusService _systemLogStatusService = new();
        private readonly CameraAccessEventService _cameraAccessEventService = new();
        private readonly CameraConfigurationService _cameraConfigurationService = new();
        private readonly AlertMessageService _alertMessageService = new();
        private readonly VoiceAnnouncementService _voiceAnnouncementService;
        private readonly HashSet<long> _userStoppedVoice;
        private SensorReading? _latestSensorReading;

        //Payal
        private readonly DispatcherTimer _sensorViolationTimer;
        private readonly DispatcherTimer _sensorReadingTimer;
        private readonly ConfigurationService _configurationService = new();
        private readonly SensorConfigurationService _sensorConfigurationService = new();
        private int _configuredSensorCount;
        public ObservableCollection<SensorViolation> ActiveSensorViolations { get; set; }
        private readonly DispatcherTimer _sensorBlinkTimer;
        private bool _sensorBlinkState;
        private bool _sensorVoiceEnabled
        {
            get => LiveAlertHost.Instance.SensorVoiceEnabled;
            set => LiveAlertHost.Instance.SensorVoiceEnabled = value;
        }

        public DashboardPage()
            : this(new User
            {
                UserName = "admin",
                FullName = "Administrator",
                Role = "ADMIN"
            })
        {
        }

        public DashboardPage(User currentUser)
        {
            InitializeComponent();

            int dashboardMembersPageSize = _configurationService.GetDashboardMembersPageSize();
            _membersPager = new ListPager<Employee>(dashboardMembersPageSize);
            _violatedMembersPager = new ListPager<Employee>(dashboardMembersPageSize);

            _currentUser = currentUser;
            ApplyCurrentUser();

            _voiceAnnouncementService = LiveAlertHost.Instance.Voice;
            _userStoppedVoice = LiveAlertHost.Instance.UserStoppedVoice;
            _voiceAnnouncementService.VoicePlayingChanged += VoiceAnnouncementService_VoicePlayingChanged;
            LiveAlertHost.Instance.Start();

            Chambers = new ObservableCollection<ChamberDashboard>();
            Employees = new ObservableCollection<Employee>();
            ConnectedRfidReaders = new ObservableCollection<RfidReaderLiveStatus>();
            DisconnectedRfidReaders = new ObservableCollection<RfidReaderLiveStatus>();
            ConnectedSensors = new ObservableCollection<SensorLiveStatus>();
            DisconnectedSensors = new ObservableCollection<SensorLiveStatus>();
            CameraViolations = new ObservableCollection<CameraAccessEventRow>();
            ConnectedCameras = new ObservableCollection<CameraLiveStatus>();
            DisconnectedCameras = new ObservableCollection<CameraLiveStatus>();
            DeviceStatusItems = new ObservableCollection<DeviceStatusItem>();
            PiRelayReaders = new ObservableCollection<RfidReader>();
            DashboardCameraPreviews = new ObservableCollection<DashboardCameraPreview>();
            ActiveSensorViolations = new ObservableCollection<SensorViolation>(); //Payal


            ChambersItemsControl.ItemsSource = Chambers;
            MembersPagerBar.Bind(_membersPager);
            MembersDataGrid.ItemsSource = _membersPager.PageItems;
            ViolatedMembersPagerBar.Bind(_violatedMembersPager);
            ViolatedMembersDataGrid.ItemsSource = _violatedMembersPager.PageItems;
            ConnectedReadersItemsControl.ItemsSource = ConnectedRfidReaders;
            DisconnectedReadersItemsControl.ItemsSource = DisconnectedRfidReaders;
            ConnectedSensorsItemsControl.ItemsSource = ConnectedSensors;
            DisconnectedSensorsItemsControl.ItemsSource = DisconnectedSensors;
            CameraViolationsItemsControl.ItemsSource = CameraViolations;
            ConnectedCamerasItemsControl.ItemsSource = ConnectedCameras;
            DisconnectedCamerasItemsControl.ItemsSource = DisconnectedCameras;
            DeviceStatusItemsControl.ItemsSource = DeviceStatusItems;
            DashboardCameraPreviewsItemsControl.ItemsSource = DashboardCameraPreviews;
            _countdownTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(1)
            };
            _countdownTimer.Tick += CountdownTimer_Tick;
            _countdownTimer.Start();

            _refreshTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(5) // Dashboard Refresh
            };
            _refreshTimer.Tick += RefreshTimer_Tick;
            _refreshTimer.Start();

            // Current Members Refresh - Every 3 Seconds 29112026
            _currentMembersRefreshTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(3)
            };

            _currentMembersRefreshTimer.Tick += CurrentMembersRefreshTimer_Tick;
            _currentMembersRefreshTimer.Start();

            var sensorAlertSettings = _configurationService.GetSensorAlertSettings(); // Payal

            _sensorViolationTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(sensorAlertSettings.SensorViolationDbCheckIntervalSeconds)
            };

            _sensorViolationTimer.Tick += SensorViolationTimer_Tick;
            _sensorViolationTimer.Start();

            _sensorReadingTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(sensorAlertSettings.CheckLiveSensorReadingInterval)
            };
            _sensorReadingTimer.Tick += SensorReadingTimer_Tick;
            _sensorReadingTimer.Start();

            _sensorBlinkTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(500)
            };

            _sensorBlinkTimer.Tick += SensorBlinkTimer_Tick;
            _sensorBlinkTimer.Start();

            Loaded += DashboardPage_Loaded;
            Unloaded += DashboardPage_Unloaded;

            SyncThemeToggleUi(ThemeService.IsDarkMode);
            ApplySciFiChrome(ThemeService.IsDarkMode);
            ThemeService.ThemeChanged += ThemeService_ThemeChanged;
            UpdateSensorVoiceButtons();
        }

        private void ThemeService_ThemeChanged(bool isDark)
        {
            Dispatcher.Invoke(() =>
            {
                SyncThemeToggleUi(isDark);
                ApplySciFiChrome(isDark);
            });
        }

        //private void SidebarToggleButton_Click(object sender, RoutedEventArgs e)
        //{
        //    bool isExpanded = SidebarToggleButton.IsChecked == true;

        //    SidebarColumn.Width = isExpanded
        //        ? new GridLength(230)
        //        : new GridLength(76);

        //    SidebarToggleButton.ToolTip = isExpanded
        //        ? "Collapse sidebar"
        //        : "Expand sidebar";
        //}

        private async void ThemeToggle_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            bool enabling = !ThemeService.IsDarkMode;

            if (enabling)
            {
                await PlaySciFiBootSequenceAsync();
                ThemeService.SetDarkMode(true);
            }
            else
            {
                ThemeService.SetDarkMode(false);
                DashboardTitleText.Text = "Live Dashboard";
            }
        }

        private async Task PlaySciFiBootSequenceAsync()
        {
            SciFiBootOverlay.Visibility = Visibility.Visible;
            SciFiBootTitle.Text = "DARK MODE ENGAGED";
            SciFiBootSubtitle.Text = "Switching to dark interface...";
            SciFiBootProgress.Width = 0;
            SciFiScanLine.Margin = new Thickness(0, 0, 0, 0);

            var progressAnim = new DoubleAnimation(0, 280, TimeSpan.FromMilliseconds(1400))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut }
            };
            SciFiBootProgress.BeginAnimation(FrameworkElement.WidthProperty, progressAnim);

            var scanAnim = new ThicknessAnimation(
                new Thickness(0, 0, 0, 0),
                new Thickness(0, Math.Max(ActualHeight, 700), 0, 0),
                TimeSpan.FromMilliseconds(1400))
            {
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
            SciFiScanLine.BeginAnimation(FrameworkElement.MarginProperty, scanAnim);

            await Task.Delay(1550);

            SciFiBootSubtitle.Text = "DARK INTERFACE ONLINE";
            await Task.Delay(450);

            SciFiBootOverlay.Visibility = Visibility.Collapsed;
            SciFiBootProgress.BeginAnimation(FrameworkElement.WidthProperty, null);
            SciFiScanLine.BeginAnimation(FrameworkElement.MarginProperty, null);
            DashboardTitleText.Text = "Live Dashboard";
        }

        //private void SyncThemeToggleUi(bool isDark)
        //{
        //    ThemeToggleStateText.Text = isDark ? "ON" : "OFF";
        //    ThemeToggleKnob.HorizontalAlignment = isDark
        //        ? HorizontalAlignment.Right
        //        : HorizontalAlignment.Left;
        //    ThemeToggleKnob.Margin = isDark
        //        ? new Thickness(0, 0, 3, 0)
        //        : new Thickness(3, 0, 0, 0);

        //    DashboardTitleText.Text = "Live Dashboard";
        //}

        private void SyncThemeToggleUi(bool isDark)
        {
            DashboardTitleText.Text = "Live Dashboard";
        }

        private void ApplySciFiChrome(bool isDark)
        {
            double overlayOpacity = isDark ? 1 : 0;
            //SidebarSciFiOverlay.Opacity = overlayOpacity;
            ContentSciFiOverlay.Opacity = overlayOpacity;

            var cardBg = (Brush)FindResource("CardBgBrush");
            var textPrimary = (Brush)FindResource("TextPrimaryBrush");
            var gridLine = (Brush)FindResource("GridLineBrush");
            var altRow = (Brush)FindResource("AltRowBgBrush");

            MembersDataGrid.Background = cardBg;
            MembersDataGrid.Foreground = textPrimary;
            MembersDataGrid.RowBackground = Brushes.Transparent;
            MembersDataGrid.AlternatingRowBackground = Brushes.Transparent;
            MembersDataGrid.HorizontalGridLinesBrush = Brushes.Transparent;
        }

        private async void DashboardPage_Loaded(object sender, RoutedEventArgs e)
        {

            await RefreshLiveDataAsync();
            await RefreshLiveSensorReadingAsync();
            await CheckSensorViolationsAsync();
        }

        private void DashboardPage_Unloaded(object sender, RoutedEventArgs e)
        {
            _countdownTimer.Stop();
            _refreshTimer.Stop();
            _currentMembersRefreshTimer.Stop(); //29112026
            _sensorReadingTimer.Stop();
            _sensorViolationTimer.Stop();
            _sensorBlinkTimer.Stop();
            ThemeService.ThemeChanged -= ThemeService_ThemeChanged;
            _voiceAnnouncementService.VoicePlayingChanged -= VoiceAnnouncementService_VoicePlayingChanged;
            DetachAllCameraPreviews();
        }

        private void VoiceAnnouncementService_VoicePlayingChanged(long transactionId, bool isPlaying)
        {
            Dispatcher.Invoke(() =>
            {
                foreach (var employee in Employees.Where(x => x.TransactionId == transactionId))
                {
                    employee.IsVoicePlaying = isPlaying;
                }

                UpdateStopAllButtonVisibility();
            });
        }

        private void SyncVoicePlayingFlags()
        {
            foreach (var employee in Employees)
            {
                employee.IsVoicePlaying =
                    _voiceAnnouncementService.IsPlaying(employee.TransactionId);
            }

            UpdateStopAllButtonVisibility();
        }

        private void UpdateStopAllButtonVisibility()
        {
            bool anyPlaying = Employees.Any(x => x.IsVoicePlaying) ||
                              _voiceAnnouncementService.HasAnyPlaying;

            StopAllVoiceButton.Visibility =
                anyPlaying ? Visibility.Visible : Visibility.Collapsed;
        }

        private void StartVoiceLoop(AnnouncementRequest announcement)
        {
            LiveAlertHost.Instance.StartVoiceLoop(announcement);
        }

        private void StopSensorVoice_Click(object sender, RoutedEventArgs e)
        {
            _sensorVoiceEnabled = false;
            _voiceAnnouncementService.StopOneTimeAnnouncements();
            UpdateSensorVoiceButtons();
        }

        private async void StartSensorVoice_Click(object sender, RoutedEventArgs e)
        {
            _sensorVoiceEnabled = true;
            UpdateSensorVoiceButtons();

            try
            {
                LiveAlertHost.Instance.RetriggerSensorAnnouncements();
                await CheckSensorViolationsAsync();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Start sensor voice failed: {ex.Message}");
            }
        }

        private void UpdateSensorVoiceButtons()
        {
            if (StopSensorVoiceButton == null || StartSensorVoiceButton == null)
            {
                return;
            }

            StopSensorVoiceButton.IsEnabled = _sensorVoiceEnabled;
            StartSensorVoiceButton.IsEnabled = !_sensorVoiceEnabled;
        }

        private void StopMemberVoice_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { DataContext: Employee employee })
            {
                return;
            }

            if (_voiceAnnouncementService.IsPlaying(employee.TransactionId))
            {
                _userStoppedVoice.Add(employee.TransactionId);
            }

            _voiceAnnouncementService.Stop(employee.TransactionId);
            employee.IsVoicePlaying = false;
            UpdateStopAllButtonVisibility();
        }

        private void StopAllVoice_Click(object sender, RoutedEventArgs e)
        {
            foreach (var employee in Employees)
            {
                if (_voiceAnnouncementService.IsPlaying(employee.TransactionId))
                {
                    _userStoppedVoice.Add(employee.TransactionId);
                }

                employee.IsVoicePlaying = false;
            }

            _voiceAnnouncementService.StopAll();
            UpdateStopAllButtonVisibility();
        }

        private async void RefreshTimer_Tick(object? sender, EventArgs e)
        {
            await RefreshLiveDataAsync();
        }

        private async void SensorReadingTimer_Tick(object? sender, EventArgs e)
        {
            await RefreshLiveSensorReadingAsync();
        }

        //29112026
        private async void CurrentMembersRefreshTimer_Tick(object? sender, EventArgs e)
        {
            await RefreshCurrentMembersAsync();
        }

        private async Task RefreshLiveSensorReadingAsync()
        {
            try
            {
                _latestSensorReading = await _monitoringService.GetCurrentSensorReadingAsync(1);
                UpdateSensorDisplay();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"Live sensor reading refresh failed: {ex.Message}");
            }
        }

        private async Task RefreshLiveDataAsync()
        {
            try
            {
                var chambers = await _monitoringService.GetChamberOccupancyAsync();
                var members = await _monitoringService.GetMembersInsideAsync(MemberFilter.Current);
                var insideIds = members.Select(x => x.TransactionId).ToHashSet();
                var violatedMembers = await _monitoringService.GetMembersInsideAsync(MemberFilter.Violated);

                _violatedMembersPager.SetItems(violatedMembers);

                foreach (var previous in Employees.ToList())
                {
                    if (!insideIds.Contains(previous.TransactionId))
                    {
                        _voiceAnnouncementService.Stop(previous.TransactionId);
                        _userStoppedVoice.Remove(previous.TransactionId);
                    }
                }

                Chambers.Clear();
                foreach (var chamber in chambers)
                {
                    Chambers.Add(chamber);
                }

                Employees.Clear();
                foreach (var member in members)
                {
                    member.IsVoicePlaying = _voiceAnnouncementService.IsPlaying(member.TransactionId);
                    Employees.Add(member);
                }

                RefreshPreviewMembers();
                UpdateCountdowns();
                UpdateDashboardSummary();
                UpdateMonitoringCameraCount();
                SyncVoicePlayingFlags();
                await RefreshRfidReaderStatusAsync();
                await RefreshSensorConnectionStatusAsync();
                await RefreshCameraDeviceStatusAsync();
                await RefreshPiDeviceStatusAsync();

                RebuildDeviceStatusItems();

                await RefreshCameraViolationsAsync();
            }
            catch (Exception ex)
            {
                _refreshTimer.Stop();
            _sensorReadingTimer.Stop();
                MessageBox.Show(ex.Message, "Dashboard",MessageBoxButton.OK,MessageBoxImage.Error);
            }
        }

        //29112026
        // 29112026
        private async Task RefreshCurrentMembersAsync()
        {
            if (_isRefreshingCurrentMembers)
                return;

            _isRefreshingCurrentMembers = true;

            try
            {
                var members = await _monitoringService.GetMembersInsideAsync(MemberFilter.Current);
                var insideIds = members.Select(x => x.TransactionId).ToHashSet();

                var violatedMembers = await _monitoringService.GetMembersInsideAsync(MemberFilter.Violated);

                _violatedMembersPager.SetItems(violatedMembers);

                foreach (var previous in Employees.ToList())
                {
                    if (!insideIds.Contains(previous.TransactionId))
                    {
                        _voiceAnnouncementService.Stop(previous.TransactionId);
                        _userStoppedVoice.Remove(previous.TransactionId);
                    }
                }

                Employees.Clear();

                foreach (var member in members)
                {
                    member.IsVoicePlaying = _voiceAnnouncementService.IsPlaying(member.TransactionId);
                    Employees.Add(member);
                }

                RefreshPreviewMembers();
                UpdateCountdowns();
                UpdateDashboardSummary();
                SyncVoicePlayingFlags();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"Current Members refresh failed: {ex.Message}");
            }
            finally
            {
                _isRefreshingCurrentMembers = false;
            }
        }

        private async Task RefreshCameraViolationsAsync()
        {
            try
            {
                var rows = await _cameraAccessEventService.GetRecentViolationsAsync(5);

                CameraViolations.Clear();
                foreach (var row in rows)
                {
                    CameraViolations.Add(row);
                }

                bool hasRows = CameraViolations.Count > 0;
                CameraViolationsScroll.Visibility =
                    hasRows ? Visibility.Visible : Visibility.Collapsed;
                NoCameraViolationsPanel.Visibility =
                    hasRows ? Visibility.Collapsed : Visibility.Visible;
                if (hasRows)
                {
                    NoCameraViolationsText.Text = "No camera violations";
                }
            }
            catch (Exception ex)
            {
                CameraViolations.Clear();
                CameraViolationsScroll.Visibility = Visibility.Collapsed;
                NoCameraViolationsText.Text = $"Could not load violations: {ex.Message}";
                NoCameraViolationsPanel.Visibility = Visibility.Visible;
            }
        }

        private async Task RefreshCameraDeviceStatusAsync()
        {
            try
            {
                var cameras = await _cameraConfigurationService.GetAllAsync();
                var sessions = CameraBackgroundMonitoringService.Instance
                    .GetStatuses()
                    .ToDictionary(status => status.CameraId);

                ConnectedCameras.Clear();
                DisconnectedCameras.Clear();

                foreach (var camera in cameras
                    .Where(c => c.IsActive)
                    .OrderBy(c => c.CameraName, StringComparer.OrdinalIgnoreCase))
                {
                    bool connected = sessions.TryGetValue(camera.CameraId, out CameraMonitorStatus? session)
                        && session.IsConnected;

                    var row = new CameraLiveStatus
                    {
                        CameraId = camera.CameraId,
                        CameraName = camera.CameraName,
                        ChamberName = camera.ChamberName,
                        IsConnected = connected
                    };

                    if (connected)
                    {
                        ConnectedCameras.Add(row);
                    }
                    else
                    {
                        DisconnectedCameras.Add(row);
                    }
                }

                SyncDashboardCameraPreviews(cameras);
            }
            catch
            {
                ConnectedCameras.Clear();
                DisconnectedCameras.Clear();
            }
        }

        private async Task RefreshPiDeviceStatusAsync()
        {
            PiRelayReaders.Clear();
            if (!_configurationService.GetShowPiStatus())
            {
                return;
            }

            try
            {
                var readers = await _rfidReaderService.GetAllAsync();
                foreach (var reader in readers
                    .Where(r => r.PiRelayEnabled)
                    .OrderBy(r => r.ReaderName, StringComparer.OrdinalIgnoreCase))
                {
                    PiRelayReaders.Add(reader);
                }
            }
            catch
            {
                PiRelayReaders.Clear();
            }
        }

        private void RebuildDeviceStatusItems()
        {
            DeviceStatusItems.Clear();

            Dictionary<string, RfidReader>? piByReaderName = null;
            if (_configurationService.GetShowPiStatus())
            {
                piByReaderName = PiRelayReaders
                    .Where(r => !string.IsNullOrWhiteSpace(r.ReaderName))
                    .GroupBy(r => r.ReaderName.Trim(), StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            }

            foreach (var reader in ConnectedRfidReaders)
            {
                DeviceStatusItems.Add(CreateRfidDeviceStatusItem(reader.ReaderName, reader.IpAddress, true, piByReaderName));
            }

            foreach (var reader in DisconnectedRfidReaders)
            {
                DeviceStatusItems.Add(CreateRfidDeviceStatusItem(reader.ReaderName, reader.IpAddress, false, piByReaderName));
            }

            foreach (var camera in ConnectedCameras)
            {
                DeviceStatusItems.Add(new DeviceStatusItem
                {
                    Name = camera.CameraName,
                    Detail = camera.ChamberName,
                    IsConnected = true
                });
            }

            foreach (var camera in DisconnectedCameras)
            {
                DeviceStatusItems.Add(new DeviceStatusItem
                {
                    Name = camera.CameraName,
                    Detail = camera.ChamberName,
                    IsConnected = false
                });
            }

            foreach (var sensor in ConnectedSensors)
            {
                DeviceStatusItems.Add(new DeviceStatusItem
                {
                    Name = sensor.SensorName,
                    Detail = sensor.LocationDisplay,
                    IsConnected = true
                });
            }

            foreach (var sensor in DisconnectedSensors)
            {
                DeviceStatusItems.Add(new DeviceStatusItem
                {
                    Name = sensor.SensorName,
                    Detail = sensor.LocationDisplay,
                    IsConnected = false
                });
            }
        }

        private static DeviceStatusItem CreateRfidDeviceStatusItem(
            string readerName,
            string ipAddress,
            bool isConnected,
            Dictionary<string, RfidReader>? piByReaderName)
        {
            var item = new DeviceStatusItem
            {
                Name = readerName,
                Detail = ipAddress,
                IsConnected = isConnected
            };

            if (piByReaderName != null
                && !string.IsNullOrWhiteSpace(readerName)
                && piByReaderName.TryGetValue(readerName.Trim(), out var pi))
            {
                item.HasPiStatus = true;
                item.IsPiOnline = pi.IsPiOnline;
                item.PiDetail = string.IsNullOrWhiteSpace(pi.PiHost) ? "relay agent" : pi.PiHost;
            }

            return item;
        }

        private void SyncDashboardCameraPreviews(IReadOnlyList<MasterCameraConfig> cameras)
        {
            var active = cameras
                .Where(c => c.IsActive)
                .OrderBy(c => PurposeSort(c.CameraPurpose))
                .ThenBy(c => c.CameraName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var wantedIds = active.Select(c => c.CameraId).ToHashSet();
            foreach (long cameraId in _previewBindings.Keys.Where(id => !wantedIds.Contains(id)).ToList())
            {
                DetachCameraPreview(cameraId);
            }

            var existing = DashboardCameraPreviews.ToDictionary(x => x.CameraId);
            DashboardCameraPreviews.Clear();

            foreach (var camera in active)
            {
                if (!existing.TryGetValue(camera.CameraId, out DashboardCameraPreview? preview))
                {
                    preview = new DashboardCameraPreview
                    {
                        CameraId = camera.CameraId,
                        CameraName = camera.CameraName,
                        ChamberName = camera.ChamberName,
                        Purpose = camera.CameraPurpose
                    };
                }

                DashboardCameraPreviews.Add(preview);
                AttachCameraPreview(camera.CameraId, preview);
            }
        }

        private void AttachCameraPreview(long cameraId, DashboardCameraPreview preview)
        {
            if (_previewBindings.ContainsKey(cameraId))
            {
                return;
            }

            CameraMonitorSession? session =
                CameraBackgroundMonitoringService.Instance.GetSession(cameraId);
            if (session == null)
            {
                preview.IsConnected = false;
                return;
            }

            void Handler(BitmapSource frame, CameraDetectionStats stats)
            {
                Dispatcher.BeginInvoke(() =>
                {
                    preview.Frame = frame;
                    preview.IsConnected = stats.IsConnected;
                });
            }

            session.FrameReady += Handler;
            session.AddFrameSubscriber();
            preview.IsConnected = session.LastStats.IsConnected;
            _previewBindings[cameraId] = new PreviewSessionBinding(session, Handler);
        }

        private void DetachCameraPreview(long cameraId)
        {
            if (!_previewBindings.TryGetValue(cameraId, out PreviewSessionBinding? binding))
            {
                return;
            }

            binding.Session.FrameReady -= binding.Handler;
            binding.Session.RemoveFrameSubscriber();
            _previewBindings.Remove(cameraId);
        }

        private void DetachAllCameraPreviews()
        {
            foreach (long cameraId in _previewBindings.Keys.ToList())
            {
                DetachCameraPreview(cameraId);
            }

            DashboardCameraPreviews.Clear();
        }

        private static int PurposeSort(string purpose)
        {
            return purpose.Trim().ToUpperInvariant() switch
            {
                "ENTRY" or "DOOR" => 0,
                "EXIT" => 1,
                "MONITORING" => 2,
                _ => 3
            };
        }

        private sealed record PreviewSessionBinding(
            CameraMonitorSession Session,
            Action<BitmapSource, CameraDetectionStats> Handler);

        private async Task RefreshRfidReaderStatusAsync()
        {
            try
            {
                var statuses = await _systemLogStatusService.GetLatestRfidStatusesAsync();

                ConnectedRfidReaders.Clear();
                DisconnectedRfidReaders.Clear();

                var connected = statuses.Where(x => x.IsConnected).ToList();
                var disconnected = statuses.Where(x => !x.IsConnected).ToList();

                foreach (var row in connected)
                {
                    ConnectedRfidReaders.Add(MapRfidLog(row));
                }

                foreach (var row in disconnected)
                {
                    DisconnectedRfidReaders.Add(MapRfidLog(row));
                }

                DateTime? lastAt = statuses.Count > 0 ? statuses.Max(x => x.CreatedAt) : null;

                RfidLastCheckedText.Text = lastAt.HasValue
                    ? $"Last checked: {lastAt:dd-MM-yyyy HH:mm:ss}"
                    : "Last checked: --";

                RfidServiceStatusText.Text = statuses.Count == 0
                    ? "No RFID reader status available."
                    : $"{connected.Count} connected · {disconnected.Count} disconnected";

                ConnectedReadersCountText.Text = $"({connected.Count})";
                DisconnectedReadersCountText.Text = $"({disconnected.Count})";

                NoConnectedReadersText.Text = statuses.Count == 0
                    ? "No RFID reader status available."
                    : "No RFID readers connected.";

                NoDisconnectedReadersText.Text = statuses.Count == 0
                    ? "No RFID reader status available."
                    : "All RFID readers are connected.";

                NoConnectedReadersText.Visibility =
                    connected.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

                NoDisconnectedReadersText.Visibility =
                    disconnected.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                ConnectedRfidReaders.Clear();
                DisconnectedRfidReaders.Clear();

                ConnectedReadersCountText.Text = "(0)";
                DisconnectedReadersCountText.Text = "(0)";

                NoConnectedReadersText.Text = $"Could not load RFID status: {ex.Message}";
                NoDisconnectedReadersText.Text = "RFID connection status unavailable.";

                NoConnectedReadersText.Visibility = Visibility.Visible;
                NoDisconnectedReadersText.Visibility = Visibility.Visible;
            }
        }

        //private async Task RefreshRfidReaderStatusAsync()
        //{
        //    try
        //    {
        //    var statuses = await _systemLogStatusService.GetLatestRfidStatusesAsync();

        //    ConnectedRfidReaders.Clear();
        //    DisconnectedRfidReaders.Clear();

        //    var connected = statuses.Where(x => x.IsConnected).ToList();
        //    var disconnected = statuses.Where(x => !x.IsConnected).ToList();

        //    foreach (var row in connected)
        //    {
        //        ConnectedRfidReaders.Add(MapRfidLog(row));
        //    }

        //    foreach (var row in disconnected)
        //    {
        //        DisconnectedRfidReaders.Add(MapRfidLog(row));
        //    }

        //    DateTime? lastAt = statuses.Count > 0 ? statuses.Max(x => x.CreatedAt) : null;
        //    RfidLastCheckedText.Text = lastAt.HasValue
        //        ? $"Last log: {lastAt:dd-MM-yyyy HH:mm:ss}"
        //        : "Last log: --";

        //    RfidServiceStatusText.Text =
        //        statuses.Count == 0
        //            ? "No RFID connection logs in system_logs."
        //            : $"{connected.Count} connected · {disconnected.Count} disconnected";

        //    ConnectedReadersCountText.Text = $"({connected.Count})";
        //    DisconnectedReadersCountText.Text = $"({disconnected.Count})";

        //    NoConnectedReadersText.Text = statuses.Count == 0
        //        ? "No RFID connection events in system_logs."
        //        : "No RFID readers connected.";
        //    NoDisconnectedReadersText.Text = statuses.Count == 0
        //        ? "No RFID disconnect events in system_logs."
        //        : "All RFID readers are connected.";

        //    NoConnectedReadersText.Visibility =
        //        connected.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        //    NoDisconnectedReadersText.Visibility =
        //        disconnected.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        //    }
        //    catch (Exception ex)
        //    {
        //        NoConnectedReadersText.Text = $"Could not load system_logs: {ex.Message}";
        //        NoDisconnectedReadersText.Text = "RFID connection history unavailable.";
        //        NoConnectedReadersText.Visibility = Visibility.Visible;
        //        NoDisconnectedReadersText.Visibility = Visibility.Visible;
        //    }
        //}

        private async Task RefreshSensorConnectionStatusAsync()
        {
            try
            {
                var statuses =
                    await _systemLogStatusService.GetLatestSensorStatusesAsync();

                ConnectedSensors.Clear();
                DisconnectedSensors.Clear();

                var connected =
                    statuses.Where(x => x.IsConnected).ToList();

                var disconnected =
                    statuses.Where(x => !x.IsConnected).ToList();

                foreach (var row in connected)
                {
                    ConnectedSensors.Add(MapSensorLog(row));
                }

                foreach (var row in disconnected)
                {
                    DisconnectedSensors.Add(MapSensorLog(row));
                }

                int connectedCount = connected.Count;
                int disconnectedCount = disconnected.Count;

                _configuredSensorCount =
                    Math.Max(1, connectedCount + disconnectedCount);

                DateTime? lastAt =
                    statuses.Count > 0
                        ? statuses.Max(x => x.CreatedAt)
                        : null;

                if (SensorLastCheckedText != null)
                {
                    SensorLastCheckedText.Text =
                        lastAt.HasValue
                            ? $"Last checked: {lastAt:dd-MM-yyyy HH:mm:ss}"
                            : "Last checked: --";
                }

                if (SensorServiceStatusText != null)
                {
                    SensorServiceStatusText.Text =
                        statuses.Count == 0
                            ? "No sensor status available."
                            : $"{connectedCount} connected · {disconnectedCount} disconnected";
                }

                if (ConnectedSensorsCountText != null)
                {
                    ConnectedSensorsCountText.Text =
                        $"({connectedCount})";
                }

                if (DisconnectedSensorsCountText != null)
                {
                    DisconnectedSensorsCountText.Text =
                        $"({disconnectedCount})";
                }

                if (NoConnectedSensorsText != null)
                {
                    NoConnectedSensorsText.Text =
                        statuses.Count == 0
                            ? "No sensor status available."
                            : "No sensors connected.";

                    NoConnectedSensorsText.Visibility =
                        connectedCount == 0
                            ? Visibility.Visible
                            : Visibility.Collapsed;
                }

                if (NoDisconnectedSensorsText != null)
                {
                    NoDisconnectedSensorsText.Text =
                        statuses.Count == 0
                            ? "No sensor status available."
                            : "All sensors are connected.";

                    NoDisconnectedSensorsText.Visibility =
                        disconnectedCount == 0
                            ? Visibility.Visible
                            : Visibility.Collapsed;
                }
            }
            catch (Exception ex)
            {
                ConnectedSensors.Clear();
                DisconnectedSensors.Clear();

                if (ConnectedSensorsCountText != null)
                {
                    ConnectedSensorsCountText.Text = "(0)";
                }

                if (DisconnectedSensorsCountText != null)
                {
                    DisconnectedSensorsCountText.Text = "(0)";
                }

                if (SensorLastCheckedText != null)
                {
                    SensorLastCheckedText.Text = "Last checked: --";
                }

                if (SensorServiceStatusText != null)
                {
                    SensorServiceStatusText.Text =
                        "Sensor connection status unavailable.";
                }

                if (NoConnectedSensorsText != null)
                {
                    NoConnectedSensorsText.Text =
                        $"Could not load sensor status: {ex.Message}";

                    NoConnectedSensorsText.Visibility =
                        Visibility.Visible;
                }

                if (NoDisconnectedSensorsText != null)
                {
                    NoDisconnectedSensorsText.Text =
                        "Sensor connection status unavailable.";

                    NoDisconnectedSensorsText.Visibility =
                        Visibility.Visible;
                }
            }
        }

        //private async Task RefreshSensorConnectionStatusAsync()
        //{
        //    try
        //    {
        //    var statuses = await _systemLogStatusService.GetLatestSensorStatusesAsync();

        //    ConnectedSensors.Clear();
        //    DisconnectedSensors.Clear();

        //    var connected = statuses.Where(x => x.IsConnected).ToList();
        //    var disconnected = statuses.Where(x => !x.IsConnected).ToList();

        //    foreach (var row in connected)
        //    {
        //        ConnectedSensors.Add(MapSensorLog(row));
        //    }

        //    foreach (var row in disconnected)
        //    {
        //        DisconnectedSensors.Add(MapSensorLog(row));
        //    }

        //    int connectedCount = ConnectedSensors.Count;
        //    int disconnectedCount = DisconnectedSensors.Count;
        //    _configuredSensorCount = Math.Max(1, connectedCount + disconnectedCount);

        //    DateTime? lastAt = statuses.Count > 0 ? statuses.Max(x => x.CreatedAt) : null;
        //    if (SensorLastCheckedText != null)
        //    {
        //        SensorLastCheckedText.Text = lastAt.HasValue
        //            ? $"Last log: {lastAt:dd-MM-yyyy HH:mm:ss}"
        //            : "Last log: --";
        //    }

        //    if (SensorServiceStatusText != null)
        //    {
        //        SensorServiceStatusText.Text =
        //            statuses.Count == 0
        //                ? "No sensor connection logs in system_logs."
        //                : $"{connectedCount} connected · {disconnectedCount} disconnected";
        //    }

        //    if (ConnectedSensorsCountText != null)
        //    {
        //        ConnectedSensorsCountText.Text = $"({connectedCount})";
        //    }

        //    if (DisconnectedSensorsCountText != null)
        //    {
        //        DisconnectedSensorsCountText.Text = $"({disconnectedCount})";
        //    }

        //    if (NoConnectedSensorsText != null)
        //    {
        //        NoConnectedSensorsText.Visibility =
        //            connectedCount == 0 ? Visibility.Visible : Visibility.Collapsed;
        //        NoConnectedSensorsText.Text = statuses.Count == 0
        //            ? "No sensor connection events in system_logs."
        //            : "No sensors connected.";
        //    }

        //    if (NoDisconnectedSensorsText != null)
        //    {
        //        NoDisconnectedSensorsText.Visibility =
        //            disconnectedCount == 0 ? Visibility.Visible : Visibility.Collapsed;
        //        NoDisconnectedSensorsText.Text = statuses.Count == 0
        //            ? "No sensor disconnect events in system_logs."
        //            : "All sensors are connected.";
        //    }
        //    }
        //    catch (Exception ex)
        //    {
        //        if (NoConnectedSensorsText != null)
        //        {
        //            NoConnectedSensorsText.Text = $"Could not load system_logs: {ex.Message}";
        //            NoConnectedSensorsText.Visibility = Visibility.Visible;
        //        }

        //        if (NoDisconnectedSensorsText != null)
        //        {
        //            NoDisconnectedSensorsText.Text = "Sensor connection history unavailable.";
        //            NoDisconnectedSensorsText.Visibility = Visibility.Visible;
        //        }
        //    }
        //}

        private static RfidReaderLiveStatus MapRfidLog(SystemLogConnectionStatus row)
        {
            string ip = row.LocationDisplay;
            int port = 0;
            int colon = row.LocationDisplay.LastIndexOf(':');
            if (colon > 0 && int.TryParse(row.LocationDisplay[(colon + 1)..], out int parsedPort))
            {
                ip = row.LocationDisplay[..colon];
                port = parsedPort;
            }

            return new RfidReaderLiveStatus
            {
                ReaderName = row.DeviceName,
                IpAddress = ip,
                Port = port,
                ReaderPurpose = row.DetailDisplay
            };
        }

        private static SensorLiveStatus MapSensorLog(SystemLogConnectionStatus row) =>
            new()
            {
                SensorName = row.DeviceName,
                LocationDisplay = row.LocationDisplay,
                DetailDisplay = $"{row.LocationDisplay} · {row.DetailDisplay}"
            };

        private void RefreshPreviewMembers()
        {
            // Mix statuses so the first page is not only violations.
            var ordered = Employees
                .OrderBy(x => x.Status switch
                {
                    "Violation" => 0,
                    "Warning" => 1,
                    "Attention" => 2,
                    _ => 3
                })
                .ThenBy(x => x.RemainingTime)
                .ToList();

            _membersPager.SetItems(ordered);

            ViewMoreMembersButton.Visibility =
                Employees.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void CountdownTimer_Tick(object? sender, EventArgs e)
        {
            UpdateCountdowns();
            UpdateDashboardSummary();
        }

        private void UpdateCountdowns()
        {
            foreach (var employee in Employees)
            {
                DateTime allowedExitTime =
                    employee.EntryTime.AddMinutes(employee.TimeThresholdMinutes);

                employee.RemainingTime = allowedExitTime - DateTime.Now;
            }
        }

        private void UpdateDashboardSummary()
        {
            int currentMembers = Employees.Count;

            MembersInsideText.Text = Employees.Count.ToString();
            ActiveChambersText.Text = Chambers.Count.ToString();

            AlertsText.Text = Employees.Count(x =>
                x.Status == "Attention" || x.Status == "Warning").ToString();

            ViolationsText.Text = Employees.Count(x =>
                x.Status == "Violation").ToString();

            int totalCapacity = Chambers.Sum(x => x.MemberThreshold);

            CurrentMembersCountText.Text =
                $"{currentMembers} / {totalCapacity}";
        }

        private void UpdateMonitoringCameraCount()
        {
            int rfidInside = Employees.Count;
            MonitoringCameraCapacityText.Text = $"/{rfidInside}";

            if (!CameraBackgroundMonitoringService.Instance.IsEnabled)
            {
                MonitoringCameraCountText.Text = "—";
                MonitoringCameraCountText.ToolTip =
                    "Background camera monitoring is disabled in appsettings.";
                return;
            }

            var monitoringSessions = CameraBackgroundMonitoringService.Instance
                .GetStatuses()
                .Where(status =>
                    string.Equals(status.Purpose, "MONITORING", StringComparison.OrdinalIgnoreCase)
                    && status.IsRunning)
                .OrderBy(status => status.ChamberName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(status => status.CameraName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (monitoringSessions.Count == 0)
            {
                MonitoringCameraCountText.Text = "—";
                MonitoringCameraCountText.ToolTip =
                    "No active MONITORING camera session. Add/activate a monitoring camera.";
                return;
            }

            var liveSettings = _configurationService.GetCameraLiveSettings();
            int cameraDetected = monitoringSessions
                .GroupBy(status => status.ChamberId)
                .Sum(group => liveSettings.AggregateMonitoringCounts(
                    group.Select(item => item.DetectedCount)));

            string aggregationLabel = liveSettings.ChamberOccupancyAggregation;
            MonitoringCameraCountText.Text = cameraDetected.ToString();
            MonitoringCameraCountText.ToolTip =
                $"Camera detected ({aggregationLabel} per chamber): {cameraDetected} · RFID inside: {rfidInside}";

            if (cameraDetected > rfidInside)
            {
                MonitoringCameraCountText.Foreground =
                    new SolidColorBrush(
                        (Color)ColorConverter.ConvertFromString("#DC2626"));
            }
            else
            {
                MonitoringCameraCountText.Foreground =
                    (Brush)FindResource("TextPrimaryBrush");
            }
        }

        private void ViewMoreCameraViolations_Click(object sender, RoutedEventArgs e)
        {
            if (!AppNavigation.CanOpen(_currentUser, "CameraAccessReport"))
            {
                return;
            }

            AppNavigation.Go(NavigationService, "CameraAccessReport", _currentUser);
        }

        private void ViewMoreMembers_Click(object sender, RoutedEventArgs e)
        {
            var window = new CurrentMembersWindow(
                Employees,
                stopMemberVoice: transactionId =>
                {
                    if (_voiceAnnouncementService.IsPlaying(transactionId))
                    {
                        _userStoppedVoice.Add(transactionId);
                    }

                    _voiceAnnouncementService.Stop(transactionId);
                    foreach (var employee in Employees.Where(x => x.TransactionId == transactionId))
                    {
                        employee.IsVoicePlaying = false;
                    }

                    UpdateStopAllButtonVisibility();
                },
                stopAllVoice: () =>
                {
                    foreach (var employee in Employees)
                    {
                        if (_voiceAnnouncementService.IsPlaying(employee.TransactionId))
                        {
                            _userStoppedVoice.Add(employee.TransactionId);
                        }

                        employee.IsVoicePlaying = false;
                    }

                    _voiceAnnouncementService.StopAll();
                    UpdateStopAllButtonVisibility();
                },
                isVoicePlaying: transactionId =>
                    _voiceAnnouncementService.IsPlaying(transactionId),
                hasAnyVoicePlaying: () =>
                    _voiceAnnouncementService.HasAnyPlaying,
                subscribeVoicePlayingChanged: handler =>
                    _voiceAnnouncementService.VoicePlayingChanged += handler,
                unsubscribeVoicePlayingChanged: handler =>
                    _voiceAnnouncementService.VoicePlayingChanged -= handler)
            {
                Owner = Window.GetWindow(this)
            };

            window.ShowDialog();
            SyncVoicePlayingFlags();
        }

        private void ApplyCurrentUser()
        {
            string displayName = string.IsNullOrWhiteSpace(_currentUser.FullName)
                ? _currentUser.UserName
                : _currentUser.FullName;

            AdminNameText.Text = displayName;
            AdminRoleText.Text = string.IsNullOrWhiteSpace(_currentUser.Role)
                ? "USER"
                : _currentUser.Role;

            AdminInitialText.Text = displayName.Length > 0
                ? displayName[..1].ToUpperInvariant()
                : "A";

            bool supervisor = AppNavigation.IsSupervisor(_currentUser);
            if (ViewMoreCameraViolationsButton != null)
            {
                ViewMoreCameraViolationsButton.Visibility =
                    supervisor ? Visibility.Collapsed : Visibility.Visible;
            }
        }

        private void AdminMenuButton_MouseLeftButtonUp( object sender,MouseButtonEventArgs e)
        {
            if (AdminMenuPopup.IsOpen)
            {
                CloseAdminMenu();
                return;
            }

            OpenAdminMenu();
        }

        private void OpenAdminMenu()
        {
            // Align dropdown's right edge with the profile button (CSS right: 0).
            AdminMenuButton.UpdateLayout();
            double buttonWidth = AdminMenuButton.ActualWidth;
            const double menuWidth = 230;
            double horizontalOffset = buttonWidth - menuWidth;

            // Keep menu inside the viewport on smaller screens.
            try
            {
                Point buttonScreen = AdminMenuButton.PointToScreen(new Point(0, 0));
                double screenWidth = SystemParameters.WorkArea.Width;
                double menuRight = buttonScreen.X + buttonWidth;
                double menuLeft = menuRight - menuWidth;

                if (menuLeft < 0)
                {
                    horizontalOffset += -menuLeft;
                }
                else if (menuRight > screenWidth)
                {
                    horizontalOffset -= menuRight - screenWidth;
                }
            }
            catch
            {
            }

            AdminMenuPopup.HorizontalOffset = horizontalOffset;
            AdminMenuPopup.VerticalOffset = 8;
            AdminMenuPopup.IsOpen = true;
            AdminMenuArrow.Text = "▲";
        }

        private void CloseAdminMenu()
        {
            AdminMenuPopup.IsOpen = false;
            AdminMenuArrow.Text = "▼";
        }

        private void AdminMenuPopup_Closed(object? sender, EventArgs e)
        {
            AdminMenuArrow.Text = "▼";
        }

        private void Logout_Click(object sender, RoutedEventArgs e)
        {
            CloseAdminMenu();
            _countdownTimer.Stop();
            _refreshTimer.Stop();
            _currentMembersRefreshTimer.Stop(); //29112026
            _sensorReadingTimer.Stop();
            LiveAlertHost.Instance.Stop();

            if (Window.GetWindow(this) is MainWindow mainWindow)
            {
                mainWindow.HideSidebar();
            }

            var navigation = NavigationService;
            navigation?.Navigate(new LoginPage());

            while (navigation?.CanGoBack == true)
            {
                navigation.RemoveBackEntry();
            }
        }

        //private void ReportsToggle_Click(object sender, RoutedEventArgs e)
        //{
        //    bool open = ReportsSubMenuPanel.Visibility != Visibility.Visible;
        //    ReportsSubMenuPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        //    ReportsArrowText.Text = open ? "▲" : "▼";
        //}

        //private void ConfigurationToggle_Click(object sender, RoutedEventArgs e) =>

        private void CodeInqLink_RequestNavigate(object sender, RequestNavigateEventArgs e)
        {
            ExternalLinks.OpenCodeInq();
            e.Handled = true;
        }

        //Payal

        private void UpdateSensorDisplay()
        {
            if (_latestSensorReading == null)
            {
                TemperatureValueText.Text = "--";
                HumidityValueText.Text = "--";
                CoValueText.Text = "--";
                Co2ValueText.Text = "--";
                OxygenValueText.Text = "--";

                return;
            }

            TemperatureValueText.Text =
                _latestSensorReading.Temperature.HasValue
                    ? $"{_latestSensorReading.Temperature:0.0} °C"
                    : "--";

            HumidityValueText.Text =
                _latestSensorReading.Humidity.HasValue
                    ? $"{_latestSensorReading.Humidity:0.0} %"
                    : "--";

            CoValueText.Text =
                _latestSensorReading.CO.HasValue
                    ? $"{_latestSensorReading.CO:0.0} PPM"
                    : "--";

            Co2ValueText.Text =
                _latestSensorReading.CO2.HasValue
                    ? $"{_latestSensorReading.CO2:0.0} PPM"
                    : "--";

            OxygenValueText.Text =
                _latestSensorReading.O2.HasValue
                    ? $"{_latestSensorReading.O2:0.0} %V/V"
                    : "--";
        }

        private async void SensorViolationTimer_Tick(object? sender,EventArgs e)
        {
            await CheckSensorViolationsAsync();
        }

        private async Task CheckSensorViolationsAsync()
        {
            try
            {
                // Make sure the latest sensor connection state is available
                // before applying the card colours/status.
                await RefreshSensorConnectionStatusAsync();

                var violations = await _monitoringService.GetActiveSensorViolationsAsync(1);

                // Update the five sensor cards
                UpdateSensorStatuses(violations);

                foreach (var violation in violations)
                {
                    ActiveSensorViolations.Add(violation);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"Sensor violation check failed: {ex.Message}");
            }
        }

        private void UpdateSensorStatuses(List<SensorViolation> violations)
        {
            SetSensorStatus(
                "Temperature",
                TemperatureCardBorder,
                TemperatureStatusBorder,
                TemperatureStatusText,
                violations);

            SetSensorStatus(
                "Humidity",
                HumidityCardBorder,
                HumidityStatusBorder,
                HumidityStatusText,
                violations);

            SetSensorStatus(
                "CO",
                CoCardBorder,
                CoStatusBorder,
                CoStatusText,
                violations);

            SetSensorStatus(
                "CO2",
                Co2CardBorder,
                Co2StatusBorder,
                Co2StatusText,
                violations);

            SetSensorStatus(
                "O2",
                OxygenCardBorder,
                OxygenStatusBorder,
                OxygenStatusText,
                violations);
        }

        private void SetSensorStatus(string parameter,Border cardBorder, Border statusBorder, TextBlock statusText,List<SensorViolation> violations)
        {
            // =========================================================
            // DISCONNECTED / NO CONNECTION STATUS
            // =========================================================

            if (!ConnectedSensors.Any())
            {
                statusText.Text = "NOT CONNECTED";

                ApplySensorCardTheme(
                    cardBorder,
                    statusBorder,
                    statusText,
                    fill: Color.FromRgb(241, 245, 249),
                    border: Color.FromRgb(203, 213, 225),
                    foreground: Color.FromRgb(71, 85, 105));

                cardBorder.Opacity = 1.0;
                statusBorder.Opacity = 1.0;

                return;
            }

            var parameterViolations = violations.Where(v => string.Equals(v.Parameter,parameter, StringComparison.OrdinalIgnoreCase)).ToList();

            // =========================
            // NORMAL
            // =========================

            if (!parameterViolations.Any())
            {
                statusText.Text = "NORMAL";
                ApplySensorCardTheme(
                    cardBorder,
                    statusBorder,
                    statusText,
                    fill: Color.FromRgb(34, 197, 94),
                    border: Color.FromRgb(21, 128, 61),
                    foreground: Color.FromRgb(20, 83, 45));
                cardBorder.Opacity = 1.0;
                statusBorder.Opacity = 1.0;
                return;
            }

            // =========================
            // CRITICAL
            // =========================

            if (parameterViolations.Any(v =>
                string.Equals(
                    v.Status,
                    "CRITICAL",
                    StringComparison.OrdinalIgnoreCase)))
            {
                statusText.Text = "CRITICAL";
                ApplySensorCardTheme(
                    cardBorder,
                    statusBorder,
                    statusText,
                    fill: Color.FromRgb(239, 68, 68),
                    border: Color.FromRgb(185, 28, 28),
                    foreground: Color.FromRgb(255, 255, 255));
                return;
            }

            // =========================
            // WARNING
            // =========================

            if (parameterViolations.Any(v =>
                string.Equals(
                    v.Status,
                    "WARNING",
                    StringComparison.OrdinalIgnoreCase)))
            {
                statusText.Text = "WARNING";
                ApplySensorCardTheme(
                    cardBorder,
                    statusBorder,
                    statusText,
                    fill: Color.FromRgb(250, 204, 21),
                    border: Color.FromRgb(202, 138, 4),
                    foreground: Color.FromRgb(113, 63, 18));
                return;
            }

            // =========================
            // FALLBACK
            // =========================

            statusText.Text = "NORMAL";
            ApplySensorCardTheme(
                cardBorder,
                statusBorder,
                statusText,
                fill: Color.FromRgb(34, 197, 94),
                border: Color.FromRgb(21, 128, 61),
                foreground: Color.FromRgb(20, 83, 45));
            cardBorder.Opacity = 1.0;
            statusBorder.Opacity = 1.0;
        }

        private static void ApplySensorCardTheme(
            Border cardBorder,
            Border statusBorder,
            TextBlock statusText,
            Color fill,
            Color border,
            Color foreground)
        {
            var fillBrush = new SolidColorBrush(fill);
            var borderBrush = new SolidColorBrush(border);
            var fgBrush = new SolidColorBrush(foreground);

            cardBorder.Background = fillBrush;
            cardBorder.BorderBrush = borderBrush;
            cardBorder.BorderThickness = new Thickness(1);

            statusBorder.Background = new SolidColorBrush(Color.FromArgb(70, 255, 255, 255));
            statusBorder.BorderBrush = borderBrush;
            statusBorder.BorderThickness = new Thickness(1);
            statusText.Foreground = fgBrush;

            if (cardBorder.Child is not Grid grid)
            {
                return;
            }

            foreach (var child in grid.Children)
            {
                if (child is TextBlock titleOrValue)
                {
                    titleOrValue.Foreground = fgBrush;
                }
            }
        }

        private void SensorBlinkTimer_Tick(object? sender,EventArgs e)
        {
            _sensorBlinkState = !_sensorBlinkState;

            UpdateSensorCardBlink(
                TemperatureCardBorder,
                TemperatureStatusText);

            UpdateSensorCardBlink(
                HumidityCardBorder,
                HumidityStatusText);

            UpdateSensorCardBlink(
                CoCardBorder,
                CoStatusText);

            UpdateSensorCardBlink(
                Co2CardBorder,
                Co2StatusText);

            UpdateSensorCardBlink(
                OxygenCardBorder,
                OxygenStatusText);
        }

        private void UpdateSensorCardBlink(Border cardBorder, TextBlock statusText)
        {
            if (statusText.Text == "NORMAL")
            {
                cardBorder.Opacity = 1.0;
                return;
            }

            cardBorder.Opacity = _sensorBlinkState
                ? 1.0
                : 0.55;
        }

        private async Task ProcessSensorAnnouncementsAsync(List<SensorViolation> violations)
        {
            var settings = _configurationService.GetSensorAlertSettings();

            if (!settings.VoiceEnabled || !_sensorVoiceEnabled)
            {
                return;
            }

            foreach (var violation in violations)
            {
                string currentSeverity =
                    violation.Status.ToUpperInvariant();

                bool severityChanged =
                    !string.Equals(
                        violation.LastAnnouncedSeverity,
                        currentSeverity,
                        StringComparison.OrdinalIgnoreCase);

                bool repeatDue =
                    violation.LastAnnouncedAt.HasValue &&
                    (DateTime.Now - ToLocalTime(violation.LastAnnouncedAt.Value))
                        >= TimeSpan.FromMinutes(
                            settings.RepeatAfterMinutes);

                bool neverAnnounced =
                    !violation.LastAnnouncedAt.HasValue;

                if (!neverAnnounced &&
                    !severityChanged &&
                    !repeatDue)
                {
                    continue;
                }

                var templates = await _alertMessageService.GetTemplatesAsync(AlertMessageService.CategorySensor,currentSeverity);

                string chamberName = $"Chamber {violation.ChamberId}";
                var voiceLines = new List<VoiceAnnouncementLine>();
                string englishCulture = settings.EnglishVoiceCulture;

                if (templates.TryGetValue(englishCulture, out string? englishTemplate) &&
                    !string.IsNullOrWhiteSpace(englishTemplate))
                {
                    voiceLines.Add(new VoiceAnnouncementLine(
                        MonitoringService.FormatSensorMessage(
                            englishTemplate,
                            violation.Parameter,
                            chamberName),
                        englishCulture,
                        playEmergencySound: true));
                }

                if (voiceLines.Count == 0)
                {
                    continue;
                }

                _voiceAnnouncementService.AnnounceOnce(voiceLines);

                await _monitoringService.MarkSensorViolationAnnouncedAsync(violation.SensorViolationsId,currentSeverity);
            }
        }

        private static DateTime ToLocalTime(DateTime value) =>
            value.Kind switch
            {
                DateTimeKind.Utc => value.ToLocalTime(),
                DateTimeKind.Local => value,
                _ => DateTime.SpecifyKind(value, DateTimeKind.Local)
            };
    }
}
