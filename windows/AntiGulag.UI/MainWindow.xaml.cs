using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using AntiGulag.Core;
using AntiGulag.Core.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.UI;

namespace AntiGulag.UI;

public sealed partial class MainWindow : Window
{
    private readonly ProfileManager _profileManager = new();
    private readonly DispatcherTimer _statusTimer = new();
    private bool _isConnected;
    private bool? _lastUiConnectedState;
    private bool _isBusy;
    private bool _suppressSelectionEvents;

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern IntPtr LoadImage(IntPtr hInst, string lpszName, uint uType, int cxDesired, int cyDesired, uint fuLoad);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    public MainWindow()
    {
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.Resize(new SizeInt32(1040, 740));


        var iconPath = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
        if (System.IO.File.Exists(iconPath))
        {
            int size = Math.Max(64, GetSystemMetrics(11));
            IntPtr hIcon = LoadImage(IntPtr.Zero, iconPath, 1, size, size, 0x0010);
            if (hIcon != IntPtr.Zero)
            {
                AppWindow.SetIcon(Microsoft.UI.Win32Interop.GetIconIdFromIcon(hIcon));
            }
        }

        LoadUiFromStorage();

        _statusTimer.Interval = TimeSpan.FromSeconds(1);
        _statusTimer.Tick += async (_, _) => await PollServiceStatusAsync();
        _statusTimer.Start();

        _ = PollServiceStatusAsync();
    }

    private void LoadUiFromStorage()
    {
        _suppressSelectionEvents = true;
        try
        {
            _profileManager.Load();

            ProfilesListView.ItemsSource = null;
            ProfilesListView.ItemsSource = _profileManager.Profiles;

            var active = _profileManager.GetActiveProfile();
            if (active != null)
            {
                ProfilesListView.SelectedItem = active;
                ActiveServerText.Text = $"Активная явка: {active.Name} ({active.Address}:{active.Port})";
            }
            else
            {
                ActiveServerText.Text = "Активная явка: не выбрана";
            }

            ModeComboBox.SelectedIndex = _profileManager.Settings.Mode == VpnMode.Tun ? 1 : 0;
            GamingModeSwitch.IsOn = _profileManager.Settings.GamingMode;

            var effectiveProfile = _profileManager.Settings.GamingMode
                ? RoutingProfile.BlockedOnly
                : _profileManager.Settings.RoutingMode;
            RoutingProfileComboBox.SelectedIndex = (int)effectiveProfile;

            GeoBlockAdsSwitch.IsOn = _profileManager.Settings.GeoBlockAds;
            DnsTextBox.Text = _profileManager.Settings.CustomDns;
            GeoStatusText.Text = GeoDataUpdater.GetStatusSummary();

            RefreshAppRulesList();
            RefreshCustomRulesList();

            UpdateRoutingControlsState();
            ResetSaveReminder();
        }
        finally
        {
            _suppressSelectionEvents = false;
        }
    }

    private void RefreshAppRulesList()
    {
        AppRulesListView.ItemsSource = null;
        AppRulesListView.ItemsSource = _profileManager.Settings.AppRules;
    }

    private void RefreshCustomRulesList()
    {
        RulesListView.ItemsSource = null;
        RulesListView.ItemsSource = _profileManager.Settings.CustomRules;
    }

    private void MarkRoutingDirty()
    {
        RoutingSaveReminderText.Text = "Есть несохранённые изменения — обязательно нажмите «Сохранить и применить», чтобы они заработали.";
        RoutingSaveReminderText.Foreground = new SolidColorBrush(Color.FromArgb(255, 251, 191, 36));
    }

    private void ResetSaveReminder()
    {
        RoutingSaveReminderText.Text = "Чтобы новые правила, приложения и профиль вступили в силу, нажмите «Сохранить и применить».";
        RoutingSaveReminderText.Foreground = new SolidColorBrush(Color.FromArgb(255, 212, 212, 216));
    }

    private void UpdateRoutingControlsState()
    {
        var isGaming = GamingModeSwitch.IsOn;

        if (isGaming)
        {
            RoutingProfileComboBox.SelectedIndex = (int)RoutingProfile.BlockedOnly;
            RoutingProfileComboBox.IsEnabled = false;
            RoutingProfileDescText.Text = "Заблокировано Игровым режимом: весь игровой, P2P и российский трафик идёт напрямую, а через VPN работают только реестр блокировок РКН (geosite/geoip:ru-blocked), YouTube, Discord и соцсети.";
            return;
        }

        RoutingProfileComboBox.IsEnabled = true;
        var profile = (RoutingProfile)RoutingProfileComboBox.SelectedIndex;

        RoutingProfileDescText.Text = profile switch
        {
            RoutingProfile.BypassRussia => "Напрямую: сайты РФ «только изнутри», Госуслуги, домены .ru/.su/.рф, российские IP (geoip:ru) и LAN. Через VPN: YouTube, Discord, соцсети и весь остальной мир.",
            RoutingProfile.BlockedOnly => "Напрямую: игры, P2P, российские сайты и весь обычный трафик. Через VPN: только заблокированные в РФ ресурсы (geosite/geoip:ru-blocked), YouTube, Discord и соцсети.",
            RoutingProfile.Global => "Напрямую: только локальная сеть 192.168.x.x и адрес самого VPN-сервера. Через VPN: весь интернет-трафик без исключений.",
            _ => ""
        };
    }

    private async Task PollServiceStatusAsync()
    {
        var status = await ServiceClient.SendCommandAsync(IpcCommandType.GetStatus, timeoutMs: 1200);
        ApplyStatusToUi(status);
    }

    private void ApplyStatusToUi(IpcResponse status)
    {
        _isConnected = status.IsRunning;

        if (_lastUiConnectedState != _isConnected)
        {
            _lastUiConnectedState = _isConnected;

            if (_isConnected)
            {
                StatusDot.Fill = new SolidColorBrush(Color.FromArgb(255, 245, 158, 11));
                StatusTitleText.Text = "НА СВОБОДЕ (ЗАЩИЩЕНО)";
                PowerButton.Content = "СВЕРНУТЬ ГОЙДУ";
                PowerButton.Style = (Style)Application.Current.Resources["ConnectedPowerButtonStyle"];
            }
            else
            {
                StatusDot.Fill = new SolidColorBrush(Color.FromArgb(255, 113, 113, 122));
                StatusTitleText.Text = "ПОД КОЛПАКОМ (ОТКЛЮЧЕНО)";
                PowerButton.Content = "ОБЪЯВИТЬ ГОЙДУ";
                PowerButton.Style = (Style)Application.Current.Resources["AmberAccentButtonStyle"];
            }
        }

        if (_isConnected)
        {
            var modeLabel = status.ActiveMode == VpnMode.Tun ? "TUN (Wintun)" : "Системный прокси";
            var effectiveRoute = _profileManager.Settings.GamingMode
                ? RoutingProfile.BlockedOnly
                : _profileManager.Settings.RoutingMode;

            var routeLabel = effectiveRoute switch
            {
                RoutingProfile.BlockedOnly => _profileManager.Settings.GamingMode ? "Заблокированное (Игровой)" : "Заблокированное",
                RoutingProfile.Global => "Всё",
                _ => "Всё, кроме РФ"
            };

            ServiceHintText.Text = $"Режим: {modeLabel} • Маршрут: {routeLabel} • Профиль: {status.ActiveProfileName}";
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(status.LastError))
                ServiceHintText.Text = status.LastError;
            else if (!string.IsNullOrWhiteSpace(status.Message))
                ServiceHintText.Text = status.Message;
            else
                ServiceHintText.Text = "Готов к запуску.";
        }

        ProxySpeedText.Text = $"↓ {FormatSpeed(status.ProxyDownBytesPerSec)}   ↑ {FormatSpeed(status.ProxyUpBytesPerSec)}";
        DirectSpeedText.Text = $"↓ {FormatSpeed(status.DirectDownBytesPerSec)}   ↑ {FormatSpeed(status.DirectUpBytesPerSec)}";

        if (status.RecentLogs.Count > 0)
        {
            LogsTextBlock.Text = string.Join(Environment.NewLine, status.RecentLogs);
        }
    }

    private static string FormatSpeed(long bytesPerSec)
    {
        if (bytesPerSec <= 0)
            return "0 КБ/с";
        if (bytesPerSec < 1024 * 1024)
            return $"{bytesPerSec / 1024.0:F1} КБ/с";
        return $"{bytesPerSec / (1024.0 * 1024.0):F2} МБ/с";
    }

    private async void PowerButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        _isBusy = true;
        PowerButton.IsEnabled = false;

        try
        {
            _profileManager.Save();

            if (!_isConnected)
            {
                ServiceHintText.Text = "Запуск фоновой службы...";
                var requireAdmin = _profileManager.Settings.Mode == VpnMode.Tun;
                var (ok, error) = await ServiceClient.EnsureServiceRunningAsync(requireAdmin);
                if (!ok)
                {
                    ServiceHintText.Text = error;
                    return;
                }
            }

            var cmd = _isConnected ? IpcCommandType.Stop : IpcCommandType.Start;
            var response = await ServiceClient.SendCommandAsync(cmd, timeoutMs: 6000);
            ApplyStatusToUi(response);
        }
        finally
        {
            PowerButton.IsEnabled = true;
            _isBusy = false;
        }
    }

    private async void PingButton_Click(object sender, RoutedEventArgs e)
    {
        PingButton.IsEnabled = false;
        PingResultText.Text = "Замер...";
        try
        {
            var response = await ServiceClient.SendCommandAsync(IpcCommandType.PingActive, timeoutMs: 5000);
            PingResultText.Text = response.PingMs >= 0 ? $"{response.PingMs} мс" : response.Message;
        }
        finally
        {
            PingButton.IsEnabled = true;
        }
    }

    private async void AddUri_Click(object sender, RoutedEventArgs e)
    {
        var input = UriInputBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(input))
            return;

        if (input.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            input.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            if (!_profileManager.Settings.SubscriptionUrls.Contains(input, StringComparer.OrdinalIgnoreCase))
            {
                _profileManager.Settings.SubscriptionUrls.Add(input);
                _profileManager.Save();
            }

            UriInputBox.Text = "";
            await SyncSubscriptionsInternalAsync();
            return;
        }

        var added = _profileManager.AddFromUri(input);
        if (added != null)
        {
            UriInputBox.Text = "";
            LoadUiFromStorage();
        }
        else
        {
            ServiceHintText.Text = "Неверный формат ссылки. Ожидается vless://... или https://...";
        }
    }

    private async void PasteClipboard_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var package = Clipboard.GetContent();
            if (package.Contains(StandardDataFormats.Text))
            {
                var text = await package.GetTextAsync();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    UriInputBox.Text = text.Trim();
                    AddUri_Click(sender, e);
                }
            }
        }
        catch { }
    }

    private async void SyncSubscriptions_Click(object sender, RoutedEventArgs e)
    {
        await SyncSubscriptionsInternalAsync();
    }

    private async Task SyncSubscriptionsInternalAsync()
    {
        SyncSubButton.IsEnabled = false;
        ServiceHintText.Text = "Обновление подписок (GitHub Gist)...";
        try
        {
            var count = await _profileManager.SyncSubscriptionsAsync();
            LoadUiFromStorage();
            ServiceHintText.Text = count > 0
                ? $"Подписки обновлены. Загружено явок: {count}"
                : "Подписки не добавлены или серверы не найдены.";

            if (_isConnected)
            {
                await ServiceClient.SendCommandAsync(IpcCommandType.Restart, timeoutMs: 6000);
            }
        }
        finally
        {
            SyncSubButton.IsEnabled = true;
        }
    }

    private async void ProfilesListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelectionEvents) return;
        if (ProfilesListView.SelectedItem is not ProfileItem selected) return;

        _profileManager.SetActiveProfile(selected.Id);
        ActiveServerText.Text = $"Активная явка: {selected.Name} ({selected.Address}:{selected.Port})";

        if (_isConnected)
        {
            await ServiceClient.SendCommandAsync(IpcCommandType.Restart, timeoutMs: 6000);
        }
    }

    private async void EditProfile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id })
            return;

        var profile = _profileManager.Profiles.FirstOrDefault(p => p.Id == id);
        if (profile == null || profile.IsSubscription)
            return;

        var nameBox = new TextBox { Header = "Название", Text = profile.Name };
        var addressBox = new TextBox { Header = "Адрес сервера (хост или IP)", Text = profile.Address };
        var portBox = new TextBox { Header = "Порт", Text = profile.Port.ToString() };
        var uuidBox = new TextBox { Header = "UUID", Text = profile.Uuid };

        var securityBox = new ComboBox { Header = "Защита (Security)", HorizontalAlignment = HorizontalAlignment.Stretch };
        securityBox.Items.Add("tls");
        securityBox.Items.Add("reality");
        securityBox.Items.Add("none");
        securityBox.SelectedItem = securityBox.Items.Contains(profile.Security.ToLowerInvariant())
            ? profile.Security.ToLowerInvariant()
            : "tls";

        var networkBox = new ComboBox { Header = "Транспорт (Type)", HorizontalAlignment = HorizontalAlignment.Stretch };
        networkBox.Items.Add("xhttp");
        networkBox.Items.Add("tcp");
        networkBox.Items.Add("ws");
        networkBox.Items.Add("grpc");
        networkBox.SelectedItem = networkBox.Items.Contains(profile.Network.ToLowerInvariant())
            ? profile.Network.ToLowerInvariant()
            : "tcp";

        var sniBox = new TextBox { Header = "SNI (Server Name)", Text = profile.Sni };
        var fpBox = new TextBox { Header = "Fingerprint (fp)", Text = profile.Fingerprint };
        var flowBox = new TextBox { Header = "Flow (например xtls-rprx-vision)", Text = profile.Flow };
        var pbkBox = new TextBox { Header = "Public Key (pbk для Reality)", Text = profile.PublicKey };
        var sidBox = new TextBox { Header = "Short ID (sid для Reality)", Text = profile.ShortId };
        var hostBox = new TextBox { Header = "Host (для xhttp / ws)", Text = profile.Host };
        var pathBox = new TextBox { Header = "Path (для xhttp / ws)", Text = profile.Path };
        var modeBox = new TextBox { Header = "Режим XHTTP (auto, packet-up, stream-up)", Text = profile.XhttpMode };
        var extraBox = new TextBox
        {
            Header = "Extra JSON (для XHTTP)",
            Text = profile.XhttpExtra,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 110
        };

        var panel = new StackPanel { Spacing = 10, MinWidth = 440 };
        panel.Children.Add(nameBox);
        panel.Children.Add(addressBox);
        panel.Children.Add(portBox);
        panel.Children.Add(uuidBox);
        panel.Children.Add(securityBox);
        panel.Children.Add(networkBox);
        panel.Children.Add(sniBox);
        panel.Children.Add(fpBox);
        panel.Children.Add(flowBox);
        panel.Children.Add(pbkBox);
        panel.Children.Add(sidBox);
        panel.Children.Add(hostBox);
        panel.Children.Add(pathBox);
        panel.Children.Add(modeBox);
        panel.Children.Add(extraBox);

        var dialog = new ContentDialog
        {
            Title = $"Редактирование: {profile.Name}",
            Content = new ScrollViewer { Content = panel, MaxHeight = 520 },
            PrimaryButtonText = "Сохранить",
            CloseButtonText = "Отмена",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = this.Content.XamlRoot
        };

        var result = await dialog.ShowAsync();
        if (result != ContentDialogResult.Primary)
            return;

        if (!int.TryParse(portBox.Text.Trim(), out int port) || port <= 0 || port > 65535)
            port = profile.Port;

        var updated = new ProfileItem
        {
            Id = profile.Id,
            Name = string.IsNullOrWhiteSpace(nameBox.Text) ? profile.Name : nameBox.Text.Trim(),
            Address = addressBox.Text.Trim(),
            Port = port,
            Uuid = uuidBox.Text.Trim(),
            Security = securityBox.SelectedItem?.ToString() ?? profile.Security,
            Network = networkBox.SelectedItem?.ToString() ?? profile.Network,
            Sni = sniBox.Text.Trim(),
            Fingerprint = fpBox.Text.Trim(),
            Flow = flowBox.Text.Trim(),
            PublicKey = pbkBox.Text.Trim(),
            ShortId = sidBox.Text.Trim(),
            Host = hostBox.Text.Trim(),
            Path = string.IsNullOrWhiteSpace(pathBox.Text) ? "/" : pathBox.Text.Trim(),
            XhttpMode = string.IsNullOrWhiteSpace(modeBox.Text) ? "auto" : modeBox.Text.Trim(),
            XhttpExtra = extraBox.Text.Trim()
        };

        if (_profileManager.UpdateManualProfile(updated))
        {
            LoadUiFromStorage();
            ServiceHintText.Text = $"Профиль «{updated.Name}» обновлён.";

            if (_isConnected && _profileManager.GetActiveProfile()?.Id == updated.Id)
            {
                await ServiceClient.SendCommandAsync(IpcCommandType.Restart, timeoutMs: 6000);
            }
        }
    }

    private static void CopyTextToClipboard(string text)
    {
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
        Clipboard.Flush();
    }

    private void CopyProfileUri_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem { Tag: string id })
            return;

        var profile = _profileManager.Profiles.FirstOrDefault(p => p.Id == id);
        if (profile == null || profile.IsSubscription)
            return;

        var uri = string.IsNullOrWhiteSpace(profile.RawUri)
            ? VlessParser.ToUri(profile)
            : profile.RawUri;

        CopyTextToClipboard(uri);
        ServiceHintText.Text = $"Ссылка vless:// для явки «{profile.Name}» скопирована в буфер.";
    }

    private void CopyProfileFullJson_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem { Tag: string id })
            return;

        var profile = _profileManager.Profiles.FirstOrDefault(p => p.Id == id);
        if (profile == null || profile.IsSubscription)
            return;

        var json = ConfigBuilder.BuildXrayConfig(profile, _profileManager.Settings);
        CopyTextToClipboard(json);
        ServiceHintText.Text = $"Полный JSON-конфиг Xray для «{profile.Name}» скопирован в буфер.";
    }

    private void CopyProfileOutboundJson_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem { Tag: string id })
            return;

        var profile = _profileManager.Profiles.FirstOrDefault(p => p.Id == id);
        if (profile == null || profile.IsSubscription)
            return;

        var json = ConfigBuilder.BuildProfileOutboundJson(profile);
        CopyTextToClipboard(json);
        ServiceHintText.Text = $"JSON outbound для «{profile.Name}» скопирован в буфер.";
    }

    private void DeleteProfile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string id })
        {
            _profileManager.RemoveProfile(id);
            LoadUiFromStorage();
        }
    }

    private async void ModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelectionEvents) return;
        _profileManager.Settings.Mode = ModeComboBox.SelectedIndex == 1 ? VpnMode.Tun : VpnMode.SystemProxy;
        _profileManager.Save();

        if (_isConnected)
        {
            await ServiceClient.SendCommandAsync(IpcCommandType.Restart, timeoutMs: 6000);
        }
    }

    private void RoutingProfileComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelectionEvents) return;
        UpdateRoutingControlsState();
        MarkRoutingDirty();
    }

    private void GamingModeSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressSelectionEvents) return;

        _suppressSelectionEvents = true;
        try
        {
            UpdateRoutingControlsState();
            MarkRoutingDirty();
        }
        finally
        {
            _suppressSelectionEvents = false;
        }
    }

    private void SettingControl_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressSelectionEvents) return;
        MarkRoutingDirty();
    }

    private async void UpdateGeoFiles_Click(object sender, RoutedEventArgs e)
    {
        UpdateGeoButton.IsEnabled = false;
        GeoUpdateHintText.Text = "Скачивание geoip.dat и geosite.dat...";

        try
        {
            await GeoDataUpdater.DownloadStagedAsync();

            var wasConnected = _isConnected;
            if (wasConnected)
            {
                GeoUpdateHintText.Text = "Применение баз и перезапуск ядра...";
                await ServiceClient.SendCommandAsync(IpcCommandType.Stop, timeoutMs: 5000);
            }

            GeoDataUpdater.CommitStagedFiles();
            GeoStatusText.Text = GeoDataUpdater.GetStatusSummary();

            if (wasConnected)
            {
                var status = await ServiceClient.SendCommandAsync(IpcCommandType.Start, timeoutMs: 6000);
                ApplyStatusToUi(status);
            }

            GeoUpdateHintText.Text = "Базы успешно обновлены!";
        }
        catch (Exception ex)
        {
            GeoUpdateHintText.Text = $"Ошибка обновления: {ex.Message}";
        }
        finally
        {
            UpdateGeoButton.IsEnabled = true;
        }
    }

    private async void SaveRoutingSettings_Click(object sender, RoutedEventArgs e)
    {
        _profileManager.Settings.GamingMode = GamingModeSwitch.IsOn;
        _profileManager.Settings.RoutingMode = GamingModeSwitch.IsOn
            ? RoutingProfile.BlockedOnly
            : (RoutingProfile)RoutingProfileComboBox.SelectedIndex;

        _profileManager.Settings.GeoBlockAds = GeoBlockAdsSwitch.IsOn;
        _profileManager.Settings.CustomDns = string.IsNullOrWhiteSpace(DnsTextBox.Text) ? "1.1.1.1" : DnsTextBox.Text.Trim();
        _profileManager.Save();

        ResetSaveReminder();
        RoutingSaveReminderText.Text = "Настройки маршрутизации сохранены и применены.";
        ServiceHintText.Text = "Настройки маршрутизации сохранены.";

        if (_isConnected)
        {
            await ServiceClient.SendCommandAsync(IpcCommandType.Restart, timeoutMs: 6000);
        }
    }

    private void AddAppRule_Click(object sender, RoutedEventArgs e)
    {
        var procName = AppProcessBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(procName)) return;

        var outbound = AppOutboundBox.SelectedIndex == 1 ? "direct" : "proxy";
        _profileManager.Settings.AppRules.RemoveAll(r => string.Equals(r.ProcessName, procName, StringComparison.OrdinalIgnoreCase));
        _profileManager.Settings.AppRules.Add(new AppRoutingRule
        {
            ProcessName = procName,
            Outbound = outbound,
            IsEnabled = true
        });

        AppProcessBox.Text = "";
        RefreshAppRulesList();
        MarkRoutingDirty();
    }

    private void DeleteAppRule_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string procName })
        {
            _profileManager.Settings.AppRules.RemoveAll(r => string.Equals(r.ProcessName, procName, StringComparison.OrdinalIgnoreCase));
            RefreshAppRulesList();
            MarkRoutingDirty();
        }
    }

    private void AddRule_Click(object sender, RoutedEventArgs e)
    {
        var pattern = RulePatternBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(pattern)) return;

        var outbound = RuleOutboundBox.SelectedIndex == 1 ? "direct" : "proxy";
        _profileManager.Settings.CustomRules.Add(new RoutingRule
        {
            Pattern = pattern,
            Outbound = outbound,
            IsEnabled = true
        });

        RulePatternBox.Text = "";
        RefreshCustomRulesList();
        MarkRoutingDirty();
    }

    private void DeleteRule_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string pattern })
        {
            _profileManager.Settings.CustomRules.RemoveAll(r => r.Pattern == pattern);
            RefreshCustomRulesList();
            MarkRoutingDirty();
        }
    }

    private async void RefreshLogs_Click(object sender, RoutedEventArgs e)
    {
        await PollServiceStatusAsync();
    }

    private void NavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is not NavigationViewItem item) return;

        switch (item.Tag?.ToString())
        {
            case "home":
                HomePanel.Visibility = Visibility.Visible;
                RoutingPanel.Visibility = Visibility.Collapsed;
                LogsPanel.Visibility = Visibility.Collapsed;
                break;

            case "routing":
                HomePanel.Visibility = Visibility.Collapsed;
                RoutingPanel.Visibility = Visibility.Visible;
                LogsPanel.Visibility = Visibility.Collapsed;
                GeoStatusText.Text = GeoDataUpdater.GetStatusSummary();
                break;

            case "logs":
                HomePanel.Visibility = Visibility.Collapsed;
                RoutingPanel.Visibility = Visibility.Collapsed;
                LogsPanel.Visibility = Visibility.Visible;
                _ = PollServiceStatusAsync();
                break;

            case "open_bin":
                AppPaths.EnsureCreated();
                Process.Start(new ProcessStartInfo("explorer.exe", AppPaths.BinDir) { UseShellExecute = true });
                NavView.SelectedItem = NavView.MenuItems[0];
                break;
        }
    }
}