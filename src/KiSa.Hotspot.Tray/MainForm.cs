using System.Diagnostics;
using System.IO;
using KiSa.Hotspot.Core;

namespace KiSa.Hotspot.Tray;

internal sealed class MainForm : Form
{
    private static readonly List<MemoryStream> IconStreams = new();
    private static readonly MemoryStream? IconOnResource = LoadIconResource("KiSa.Hotspot.Tray.app-on.ico");
    private static readonly MemoryStream? IconOffResource = LoadIconResource("KiSa.Hotspot.Tray.app-off.ico");
    private static readonly Icon AppIconOn = LoadAppIcon(IconOnResource);
    private static readonly Icon AppIconOff = LoadAppIcon(IconOffResource);
    private static readonly Icon[] BusyStartIcons = LoadBusyIcons("start");
    private static readonly Icon[] BusyStopIcons = LoadBusyIcons("stop");
    private readonly IpcClient _client = new();
    private readonly NotifyIcon _notifyIcon;
    private readonly ToolStripMenuItem _toggleMenuItem;
    private readonly System.Windows.Forms.Timer _refreshTimer = new() { Interval = 2000 };
    private readonly System.Windows.Forms.Timer _animTimer = new() { Interval = 110 };
    private bool _animating;
    private bool _animStarting;
    private int _animIndex;
    private readonly Button _toggleButton = new()
    {
        Text = "Включить хотспот",
        AutoSize = false,
        Width = 240,
        Height = 42,
        Font = new Font("Segoe UI", 11F, FontStyle.Bold),
    };
    private readonly Label _engineLabel = new() { AutoSize = true, MaximumSize = new Size(680, 0) };
    private readonly Label _upstreamLabel = new() { AutoSize = true, MaximumSize = new Size(680, 0) };
    private readonly ComboBox _upstreamCombo = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 320 };
    private readonly Label _hotspotLabel = new() { AutoSize = true, MaximumSize = new Size(680, 0) };
    private readonly Label _clientsLabel = new() { AutoSize = true, MaximumSize = new Size(680, 0) };
    private readonly Label _driverLabel = new() { AutoSize = true };
    private readonly Label _serviceLabel = new() { AutoSize = true };
    private readonly Label _messageLabel = new() { AutoSize = true, MaximumSize = new Size(680, 0) };
    private readonly CheckBox _startWithWindowsCheck = new() { Text = "Запускать при загрузке системы", AutoSize = true, Enabled = false };
    private readonly RadioButton _startupOffRadio = new() { Text = "Запускать выключенным", AutoSize = true, Margin = new Padding(20, 3, 3, 3), Enabled = false };
    private readonly RadioButton _startupOnRadio = new() { Text = "Запускать включённым", AutoSize = true, Margin = new Padding(20, 3, 3, 3), Enabled = false };
    private readonly RadioButton _startupLastRadio = new() { Text = "Помнить последнее состояние", AutoSize = true, Margin = new Padding(20, 3, 3, 3), Enabled = false };
    private readonly TextBox _localProbeBox = new() { Width = 180 };
    private readonly Button _driverSiteButton = new() { Text = "Сайт WinpkFilter", AutoSize = true };
    private readonly Button _licenseButton = new() { Text = "Лицензия NT Kernel", AutoSize = true };
    private readonly Button _installButton = new() { Text = "Установить службу", AutoSize = true, Visible = false };
    private readonly List<string?> _comboIps = new();
    private readonly bool _startMinimized;
    private IpcStatus? _lastStatus;
    private bool _updatingUi;
    private bool _refreshing;
    private bool _busy;
    private bool _exiting;
    private bool? _lastAutostartApplied;

    public MainForm(bool startMinimized = false)
    {
        _startMinimized = startMinimized;
        Text = "KiSa Hotspot";
        Icon = AppIconOn;
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(720, 580);
        Font = new Font("Segoe UI", 9F);

        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            Padding = new Padding(16),
            AutoScroll = true,
        };
        for (var i = 0; i < 12; i++)
        {
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        }

        panel.Controls.Add(new Label
        {
            Text = "KiSa Hotspot",
            AutoSize = true,
            Font = new Font("Segoe UI", 15F, FontStyle.Bold),
            Margin = new Padding(3, 0, 3, 10),
        }, 0, 0);

        _toggleButton.Click += async (_, _) => await ToggleEngineAsync();
        panel.Controls.Add(_toggleButton, 0, 1);
        panel.Controls.Add(_engineLabel, 0, 2);
        panel.Controls.Add(_upstreamLabel, 0, 3);

        var upstreamPanel = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight };
        upstreamPanel.Controls.Add(new Label { Text = "Интернет через:", AutoSize = true, Margin = new Padding(0, 6, 8, 0) });
        _upstreamCombo.SelectedIndexChanged += async (_, _) => await OnUpstreamChangedAsync();
        upstreamPanel.Controls.Add(_upstreamCombo);
        panel.Controls.Add(upstreamPanel, 0, 4);

        panel.Controls.Add(_hotspotLabel, 0, 5);
        panel.Controls.Add(_clientsLabel, 0, 6);

        var statusPanel = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight };
        statusPanel.Controls.Add(_driverLabel);
        statusPanel.Controls.Add(new Label { Text = "   ", AutoSize = true });
        statusPanel.Controls.Add(_serviceLabel);
        panel.Controls.Add(statusPanel, 0, 7);
        panel.Controls.Add(_messageLabel, 0, 8);

        var settingsGroup = new GroupBox { Text = "Настройки", AutoSize = true, Dock = DockStyle.Top };
        var settingsPanel = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, Dock = DockStyle.Fill, Padding = new Padding(8) };
        _startWithWindowsCheck.CheckedChanged += async (_, _) => await SaveSettingsFromUiAsync();
        _startupOffRadio.CheckedChanged += async (_, _) => { if (_startupOffRadio.Checked) await SaveSettingsFromUiAsync(); };
        _startupOnRadio.CheckedChanged += async (_, _) => { if (_startupOnRadio.Checked) await SaveSettingsFromUiAsync(); };
        _startupLastRadio.CheckedChanged += async (_, _) => { if (_startupLastRadio.Checked) await SaveSettingsFromUiAsync(); };
        _localProbeBox.Leave += async (_, _) => await SaveSettingsFromUiAsync();
        settingsPanel.Controls.Add(_startWithWindowsCheck);
        settingsPanel.Controls.Add(new Label
        {
            Text = "Если запускать хотспот:",
            AutoSize = true,
            Margin = new Padding(20, 4, 3, 0),
        });
        settingsPanel.Controls.Add(_startupOffRadio);
        settingsPanel.Controls.Add(_startupOnRadio);
        settingsPanel.Controls.Add(_startupLastRadio);
        var probePanel = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight };
        probePanel.Controls.Add(new Label
        {
            Text = "Локальный адрес для диагностики (необязательно):",
            AutoSize = true,
            Margin = new Padding(0, 6, 8, 0),
        });
        probePanel.Controls.Add(_localProbeBox);
        settingsPanel.Controls.Add(probePanel);
        settingsGroup.Controls.Add(settingsPanel);
        panel.Controls.Add(settingsGroup, 0, 9);

        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = true };
        var refreshButton = new Button { Text = "Обновить", AutoSize = true };
        refreshButton.Click += async (_, _) => await RefreshAsync();
        var diagnosticsButton = new Button { Text = "Скопировать диагностику", AutoSize = true };
        diagnosticsButton.Click += async (_, _) => await CopyDiagnosticsAsync();
        _driverSiteButton.Click += (_, _) => OpenUrl(WinpkFilterInfo.ProductUrl);
        _licenseButton.Click += (_, _) => OpenUrl(WinpkFilterInfo.LicensingUrl);
        _installButton.Click += async (_, _) => await InstallServiceAsync();
        buttons.Controls.AddRange(new Control[]
        {
            refreshButton, diagnosticsButton, _driverSiteButton, _licenseButton, _installButton,
        });
        panel.Controls.Add(buttons, 0, 10);

        panel.Controls.Add(new Label
        {
            AutoSize = true,
            MaximumSize = new Size(680, 0),
            Text = "KiSa Hotspot не изменяет IP-адреса и маршруты Windows. Для коррекции NAT используется отдельно установленный драйвер Windows Packet Filter (WinpkFilter) от NT Kernel; драйвер не входит в поставку.",
        }, 0, 11);
        Controls.Add(panel);

        var menu = new ContextMenuStrip();
        menu.Items.Add("Открыть", null, (_, _) => ShowFromTray());
        _toggleMenuItem = new ToolStripMenuItem("Включить хотспот", null, async (_, _) => await ToggleEngineAsync());
        menu.Items.Add(_toggleMenuItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Выход", null, (_, _) =>
        {
            _exiting = true;
            Close();
        });
        _notifyIcon = new NotifyIcon
        {
            Icon = AppIconOff,
            Text = "KiSa Hotspot",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _notifyIcon.DoubleClick += async (_, _) => await ToggleEngineAsync();

        Resize += (_, _) =>
        {
            if (WindowState == FormWindowState.Minimized)
            {
                Hide();
            }
        };
        _animTimer.Tick += (_, _) => OnAnimationTick();
        FormClosing += (_, e) =>
        {
            if (!_exiting && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                return;
            }

            _refreshTimer.Stop();
            _refreshTimer.Dispose();
            _animTimer.Stop();
            _animTimer.Dispose();
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
        };
        Shown += async (_, _) =>
        {
            if (_startMinimized)
            {
                BeginInvoke(new Action(Hide));
            }

            await RefreshAsync();
            _refreshTimer.Start();
        };
        _refreshTimer.Tick += async (_, _) => await RefreshAsync();
    }

    private static MemoryStream? LoadIconResource(string resourceName)
    {
        try
        {
            using var resource = typeof(MainForm).Assembly.GetManifestResourceStream(resourceName);
            if (resource is null)
            {
                return null;
            }

            var copy = new MemoryStream();
            resource.CopyTo(copy);
            copy.Position = 0;
            IconStreams.Add(copy);
            return copy;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static Icon[] LoadBusyIcons(string prefix)
    {
        var icons = new List<Icon>();
        for (var i = 1; i <= 8; i++)
        {
            try
            {
                var stream = LoadIconResource($"KiSa.Hotspot.Tray.busy.{prefix}-{i}.ico");
                if (stream is not null)
                {
                    icons.Add(new Icon(stream));
                }
            }
            catch (Exception)
            {
            }
        }

        return icons.ToArray();
    }

    private static Icon LoadAppIcon(MemoryStream? resource)
    {
        try
        {
            if (resource is not null)
            {
                return new Icon(resource);
            }
        }
        catch (Exception)
        {
        }

        try
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exe))
            {
                var icon = Icon.ExtractAssociatedIcon(exe);
                if (icon is not null)
                {
                    return icon;
                }
            }
        }
        catch (Exception)
        {
        }

        return SystemIcons.Application;
    }

    public void ShowFromTray()
    {
        if (IsDisposed)
        {
            return;
        }

        if (InvokeRequired)
        {
            BeginInvoke(new Action(ShowFromTray));
            return;
        }

        Show();
        if (WindowState == FormWindowState.Minimized)
        {
            WindowState = FormWindowState.Normal;
        }

        Activate();
        BringToFront();
    }

    private async Task RefreshAsync()
    {
        if (_refreshing)
        {
            return;
        }

        _refreshing = true;
        _refreshTimer.Stop();
        try
        {
            var response = await _client.SendAsync(new IpcRequest("status"), connectTimeoutMs: 600, requestTimeoutMs: 15000);
            if (response.Status is { } snapshot)
            {
                ApplySnapshot(snapshot);
                if (!response.Ok && !string.IsNullOrWhiteSpace(response.Error))
                {
                    _messageLabel.Text = response.Error!;
                }
            }
            else
            {
                ShowServiceUnavailable(response.Error ?? "Служба KiSa Hotspot недоступна.");
            }
        }
        catch (Exception ex)
        {
            ShowServiceUnavailable(ex.Message);
        }
        finally
        {
            _refreshing = false;
            if (!IsDisposed && !_exiting)
            {
                _refreshTimer.Start();
            }
        }
    }

    private void StartBusyAnimation(bool starting)
    {
        if (_animating && _animStarting == starting)
        {
            return;
        }

        var frames = starting ? BusyStartIcons : BusyStopIcons;
        if (frames.Length == 0)
        {
            return;
        }

        _animStarting = starting;
        _animating = true;
        _animIndex = 1 % frames.Length;
        _notifyIcon.Icon = frames[0];
        _notifyIcon.Text = starting ? "KiSa Hotspot — включение…" : "KiSa Hotspot — выключение…";
        _animTimer.Start();
    }

    private void StopBusyAnimation()
    {
        if (!_animating)
        {
            return;
        }

        _animating = false;
        _animTimer.Stop();
    }

    private void OnAnimationTick()
    {
        if (!_animating)
        {
            return;
        }

        var frames = _animStarting ? BusyStartIcons : BusyStopIcons;
        if (frames.Length == 0)
        {
            return;
        }

        _notifyIcon.Icon = frames[_animIndex % frames.Length];
        _animIndex = (_animIndex + 1) % frames.Length;
    }

    private void ShowServiceUnavailable(string error)
    {
        StopBusyAnimation();
        _lastStatus = null;
        _serviceLabel.Text = "Служба KiSa Hotspot: недоступна";
        _messageLabel.Text = (string.IsNullOrWhiteSpace(error) ? "Служба KiSa Hotspot не запущена." : error)
            + Environment.NewLine + "Установите и запустите службу (потребуются права администратора).";
        _toggleButton.Enabled = false;
        _toggleMenuItem.Enabled = false;
        _upstreamCombo.Enabled = false;
        _startWithWindowsCheck.Enabled = false;
        _startupOffRadio.Enabled = false;
        _startupOnRadio.Enabled = false;
        _startupLastRadio.Enabled = false;
        _localProbeBox.Enabled = false;
        _driverSiteButton.Enabled = false;
        _licenseButton.Enabled = false;
        _installButton.Visible = true;
        _installButton.Enabled = !_busy;
        _notifyIcon.Icon = AppIconOff;
        Icon = AppIconOff;
        _notifyIcon.Text = "KiSa Hotspot — служба недоступна";
    }

    private void ApplySnapshot(IpcStatus status)
    {
        _lastStatus = status;
        _updatingUi = true;
        try
        {
            var busyEngine = status.Engine.State is EngineState.Starting or EngineState.Stopping;
            var running = status.Engine.State == EngineState.Running;
            _toggleButton.Text = status.Engine.State switch
            {
                EngineState.Running => "Выключить хотспот",
                EngineState.Starting => "Запуск…",
                EngineState.Stopping => "Остановка…",
                _ => "Включить хотспот",
            };
            _toggleButton.Enabled = !_busy && !busyEngine;
            _toggleMenuItem.Enabled = !_busy && !busyEngine;
            _toggleMenuItem.Text = running ? "Выключить хотспот" : "Включить хотспот";

            _engineLabel.Text = $"Движок: {status.Engine.State} — {status.Engine.Message}";
            if (running)
            {
                _engineLabel.Text += Environment.NewLine
                    + $"Сессии: исх. {status.Engine.OutRewritten}, вх. {status.Engine.InRewritten}; активных {status.Nat.ActiveMappings}";
            }

            var mode = string.IsNullOrWhiteSpace(status.Settings.ManualUpstreamIp)
                ? "авто"
                : "вручную: " + status.Settings.ManualUpstreamIp;
            _upstreamLabel.Text = status.Upstream.SelectedIp is not null
                ? $"Исходящий IP: {status.Upstream.SelectedIp} ({mode}; {status.Upstream.InterfaceName})"
                : $"Исходящий IP: не выбран{(status.Upstream.Warning is not null ? " — " + status.Upstream.Warning : string.Empty)}";
            UpdateUpstreamCombo(status, !busyEngine && !running);

            _hotspotLabel.Text = status.Hotspot.Available
                ? $"Хотспот: {(status.Hotspot.IsOn ? "включён" : "выключен")}, SSID: {status.Hotspot.Ssid ?? "-"}, клиентов: {status.Hotspot.ClientCount}/{status.Hotspot.MaxClientCount}"
                : "Хотспот: недоступен — " + status.Hotspot.Message;
            _clientsLabel.Text = BuildClientsText(status.Clients);
            _driverLabel.Text = WinpkFilterRequirement.DescribeDriver(status.Upstream, status.Driver);
            var needDriver = WinpkFilterRequirement.IsCorrectionNeeded(status.Upstream);
            _driverSiteButton.Enabled = needDriver;
            _licenseButton.Enabled = needDriver;
            _serviceLabel.Text = "Служба: доступна";
            _installButton.Visible = false;

            _startWithWindowsCheck.Enabled = true;
            _localProbeBox.Enabled = true;
            _startWithWindowsCheck.Checked = status.Settings.StartWithWindows;
            _startupOffRadio.Checked = status.Settings.StartupMode == StartupMode.Off;
            _startupOnRadio.Checked = status.Settings.StartupMode == StartupMode.On;
            _startupLastRadio.Checked = status.Settings.StartupMode == StartupMode.LastState;
            var startupModeEnabled = status.Settings.StartWithWindows;
            _startupOffRadio.Enabled = startupModeEnabled;
            _startupOnRadio.Enabled = startupModeEnabled;
            _startupLastRadio.Enabled = startupModeEnabled;
            if (!_localProbeBox.Focused)
            {
                _localProbeBox.Text = status.Settings.LocalProbeAddress ?? string.Empty;
            }

            if (_lastAutostartApplied != status.Settings.StartWithWindows)
            {
                TrayAutostart.Apply(status.Settings.StartWithWindows);
                _lastAutostartApplied = status.Settings.StartWithWindows;
            }

            if (busyEngine)
            {
                StartBusyAnimation(status.Engine.State == EngineState.Starting);
                Icon = AppIconOff;
            }
            else
            {
                StopBusyAnimation();
                var stateIcon = running ? AppIconOn : AppIconOff;
                _notifyIcon.Icon = stateIcon;
                Icon = stateIcon;
                _notifyIcon.Text = running ? "KiSa Hotspot — включён" : "KiSa Hotspot — выключен";
            }

            _messageLabel.Text = BuildMessage(status);
        }
        finally
        {
            _updatingUi = false;
        }
    }

    private void UpdateUpstreamCombo(IpcStatus status, bool selectionEnabled)
    {
        _upstreamCombo.Items.Clear();
        _comboIps.Clear();
        _comboIps.Add(null);
        _upstreamCombo.Items.Add(status.Upstream.SelectedIp is not null
            ? $"Авто — {status.Upstream.SelectedIp}"
            : "Авто");
        foreach (var candidate in status.Upstream.Candidates)
        {
            _comboIps.Add(candidate.IpAddress);
            _upstreamCombo.Items.Add($"{status.Upstream.InterfaceName} — {candidate.IpAddress}"
                + (candidate.IsPrivate ? " (локальный)" : string.Empty));
        }

        var selectedIndex = 0;
        var manual = status.Settings.ManualUpstreamIp;
        if (!string.IsNullOrWhiteSpace(manual))
        {
            var found = _comboIps.FindIndex(i => string.Equals(i, manual, StringComparison.OrdinalIgnoreCase));
            if (found >= 0)
            {
                selectedIndex = found;
            }
        }

        if (_upstreamCombo.Items.Count > 0)
        {
            _upstreamCombo.SelectedIndex = selectedIndex;
        }

        _upstreamCombo.Enabled = selectionEnabled && status.Upstream.Candidates.Count > 1;
    }

    private static string BuildClientsText(IReadOnlyList<HotspotClient> clients)
    {
        if (clients.Count == 0)
        {
            return "Подключено: 0";
        }

        var lines = new List<string> { $"Подключено: {clients.Count}" };
        foreach (var client in clients.Take(8))
        {
            var names = client.HostNames.Count > 0 ? " — " + string.Join(", ", client.HostNames) : string.Empty;
            lines.Add("  " + client.MacAddress + names);
        }

        if (clients.Count > 8)
        {
            lines.Add($"  … и ещё {clients.Count - 8}");
        }

        return string.Join(Environment.NewLine, lines);
    }

    private static string BuildMessage(IpcStatus status)
    {
        var messages = new List<string>();
        if (status.Engine.State == EngineState.Faulted && !string.IsNullOrWhiteSpace(status.Engine.Message))
        {
            messages.Add(status.Engine.Message);
        }

        if (!string.IsNullOrWhiteSpace(status.Upstream.Warning)
            && !string.Equals(status.Upstream.Warning, status.Engine.Message, StringComparison.Ordinal))
        {
            messages.Add(status.Upstream.Warning!);
        }

        if (!status.Driver.Running && WinpkFilterRequirement.IsCorrectionNeeded(status.Upstream))
        {
            messages.Add("Для коррекции NAT установите WinpkFilter с официального сайта NT Kernel (кнопка «Сайт WinpkFilter»).");
        }

        if (!status.Hotspot.Available)
        {
            messages.Add(status.Hotspot.Message);
        }

        return string.Join(Environment.NewLine, messages.Distinct());
    }

    private async Task ToggleEngineAsync()
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        _refreshTimer.Stop();
        var starting = _lastStatus?.Engine.State != EngineState.Running;
        _toggleButton.Enabled = false;
        _toggleButton.Text = starting ? "Запуск…" : "Остановка…";
        _toggleMenuItem.Enabled = false;
        _toggleMenuItem.Text = starting ? "Запуск…" : "Остановка…";
        StartBusyAnimation(starting);
        try
        {
            var command = starting ? "start" : "stop";
            var response = await _client.SendAsync(new IpcRequest(command), connectTimeoutMs: 800, requestTimeoutMs: 90000);
            if (response.Status is { } snapshot)
            {
                ApplySnapshot(snapshot);
                if (!response.Ok && !string.IsNullOrWhiteSpace(response.Error))
                {
                    _messageLabel.Text = response.Error!;
                }
            }
            else
            {
                ShowServiceUnavailable(response.Error ?? "Служба KiSa Hotspot недоступна.");
            }
        }
        catch (Exception ex)
        {
            _messageLabel.Text = "Ошибка управления движком: " + ex.Message;
        }
        finally
        {
            _busy = false;
            StopBusyAnimation();
            await RefreshAsync();
        }
    }

    private async Task OnUpstreamChangedAsync()
    {
        if (_updatingUi || _lastStatus is not { } last || _upstreamCombo.SelectedIndex < 0 || _upstreamCombo.SelectedIndex >= _comboIps.Count)
        {
            return;
        }

        var settings = new AppSettings
        {
            ManualUpstreamIp = _comboIps[_upstreamCombo.SelectedIndex],
            LocalProbeAddress = last.Settings.LocalProbeAddress,
            StartWithWindows = last.Settings.StartWithWindows,
            StartupMode = last.Settings.StartupMode,
        };
        var response = await _client.SendAsync(new IpcRequest("settings-update", settings), connectTimeoutMs: 800, requestTimeoutMs: 15000);
        if (response.Status is { } snapshot)
        {
            ApplySnapshot(snapshot);
        }

        if (!response.Ok)
        {
            _messageLabel.Text = "Не удалось сохранить выбор IP: " + (response.Error ?? "неизвестная ошибка");
        }
    }

    private async Task SaveSettingsFromUiAsync()
    {
        if (_updatingUi || _lastStatus is not { } last)
        {
            return;
        }

        var startupMode = _startupOnRadio.Checked
            ? StartupMode.On
            : _startupLastRadio.Checked
                ? StartupMode.LastState
                : StartupMode.Off;
        var settings = new AppSettings
        {
            ManualUpstreamIp = last.Settings.ManualUpstreamIp,
            LocalProbeAddress = string.IsNullOrWhiteSpace(_localProbeBox.Text) ? null : _localProbeBox.Text.Trim(),
            StartWithWindows = _startWithWindowsCheck.Checked,
            StartupMode = startupMode,
        };
        var response = await _client.SendAsync(new IpcRequest("settings-update", settings), connectTimeoutMs: 800, requestTimeoutMs: 15000);
        if (response.Status is { } snapshot)
        {
            ApplySnapshot(snapshot);
        }

        if (!response.Ok)
        {
            _messageLabel.Text = "Не удалось сохранить настройки: " + (response.Error ?? "неизвестная ошибка");
        }
        else
        {
            TrayAutostart.Apply(settings.StartWithWindows);
            _lastAutostartApplied = settings.StartWithWindows;
        }
    }

    private async Task CopyDiagnosticsAsync()
    {
        try
        {
            var response = await _client.SendAsync(new IpcRequest("diagnostics"), connectTimeoutMs: 1000, requestTimeoutMs: 60000);
            if (response.Ok && response.Diagnostics is not null)
            {
                if (response.Status is { } snapshot)
                {
                    ApplySnapshot(snapshot);
                }

                Clipboard.SetText(response.Diagnostics);
                _messageLabel.Text = "Диагностика скопирована в буфер обмена."
                    + (response.ReportPath is not null ? Environment.NewLine + "Файл: " + response.ReportPath : string.Empty);
            }
            else
            {
                _messageLabel.Text = "Ошибка диагностики: " + (response.Error ?? "служба недоступна");
            }
        }
        catch (Exception ex)
        {
            _messageLabel.Text = "Ошибка диагностики: " + ex.Message;
        }
    }

    private async Task InstallServiceAsync()
    {
        var serviceExe = FindServiceExecutable();
        if (serviceExe is null)
        {
            MessageBox.Show(
                "Не найден KiSa.Hotspot.Service.exe рядом с приложением. Установите службу командой KiSa.Hotspot.Service.exe install из консоли с правами администратора.",
                "KiSa Hotspot",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        var answer = MessageBox.Show(
            "Установить и запустить службу Windows «KiSaHotspotService»? Потребуются права администратора (UAC).",
            "KiSa Hotspot",
            MessageBoxButtons.OKCancel,
            MessageBoxIcon.Question);
        if (answer != DialogResult.OK)
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(serviceExe)
            {
                UseShellExecute = true,
                Verb = "runas",
                Arguments = "install --start",
            });
            _messageLabel.Text = "Запущена установка службы. Подтвердите запрос UAC, затем нажмите «Обновить».";
        }
        catch (Exception ex)
        {
            _messageLabel.Text = "Установка службы отменена или не удалась: " + ex.Message;
        }

        await Task.CompletedTask;
    }

    private static string? FindServiceExecutable()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "KiSa.Hotspot.Service.exe"),
            Path.Combine(AppContext.BaseDirectory, "..", "KiSa.Hotspot.Service.exe"),
        };
        foreach (var candidate in candidates)
        {
            try
            {
                var fullPath = Path.GetFullPath(candidate);
                if (File.Exists(fullPath))
                {
                    return fullPath;
                }
            }
            catch (Exception)
            {
            }
        }

        return null;
    }

    private static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception)
        {
        }
    }
}
