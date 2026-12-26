using ArkAdmin.Data;
using ArkAdmin.Game;
using ArkAdmin.Settings;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;
using Windows.System;
using WinRT.Interop;

namespace ArkAdmin;

public sealed partial class MainWindow : Window
{
    private sealed record BrowseState(string Query = "", string Category = "", string Source = "", int Page = 0,
        string? SelectedPath = null, string? SaddlePath = null);
    private static readonly string DataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ArkAscendedAdmin");
    private readonly AdminPasswordStore _passwordStore = new(DataDirectory);
    private string? _savedPassword;
    private readonly Dictionary<CatalogSection, BrowseState> _views = new();
    private readonly Dictionary<CatalogSection, (List<string> Categories, List<string> Sources)> _filters = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly DispatcherTimer _sessionTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private Catalog? _catalog;
    private GameWindow? _authorized;
    private CatalogEntry? _selected;
    private CatalogSection _section = CatalogSection.Items;
    private BrowseState? _restoringView;
    private bool _ready, _busy, _bindingItems, _switching, _closed, _compact, _reviewingAdminAction;
    private int _searchVersion, _page, _pageCount = 1, _consoleKey = 0xC0;
    private (CatalogSection Section, string Query, string Category, string Source)? _requestedFilters;
    private readonly Dictionary<int, string> _keys = new()
    {
        [0xC0] = "反引号 / 波浪号 (` / ~)", [0x09] = "Tab", [0x2D] = "Insert",
        [0xDC] = "反斜杠 (\\)", [0xBF] = "斜杠 (/)", [0xBA] = "分号 (;)", [0xDE] = "引号 (')"
    };

    public MainWindow()
    {
        InitializeComponent();
        TitleVersion.Text = $"v{typeof(MainWindow).Assembly.GetName().Version!.ToString(3)}";
        Title += $" {TitleVersion.Text}";
        AdminPage.ActionRequested += RunAdminAction;
        AdminPage.CopyRequested += (action, spec) => CopyText(action.ConsoleText, AdminCommandsView.ActionLabel(action), spec);
        AdminPage.FavoriteRequested += FavoriteRequested;
        InitializeStatEditors();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(DragArea);
        SystemBackdrop = new MicaBackdrop();
        AppWindow.SetIcon(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "ArkAdmin.ico"));
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        double scale = Native.GetDpiForWindow(WindowNative.GetWindowHandle(this)) / 96d;
        AppWindow.Resize(new SizeInt32(Math.Min(area.Width, (int)(1140 * scale)), Math.Min(area.Height, (int)(780 * scale))));
        for (int i = 1; i <= 12; i++) _keys[0x6F + i] = $"F{i}";
        for (int i = 'A'; i <= 'Z'; i++) _keys[i] = ((char)i).ToString();
        for (int i = '0'; i <= '9'; i++) _keys[i] = ((char)i).ToString();
        KeyPicker.ItemsSource = _keys.Values.ToArray();
        KeyPicker.SelectedItem = _keys[_consoleKey];
        _sessionTimer.Tick += SessionTick;
        Root.Loaded += Initialize;
        try
        {
            _savedPassword = _passwordStore.Load();
            if (_savedPassword is not null)
            {
                Password.Password = _savedPassword;
                RememberPassword.IsChecked = true;
            }
        }
        catch (Exception ex) { Message("无法读取已记住的密码", ex.Message, InfoBarSeverity.Warning); }
        _ready = true;
        RefreshForm();
        Closed += (_, _) =>
        {
            _closed = true;
            _lifetime.Cancel();
            _sessionTimer.Stop();
            if (!_busy) ClearSession();
        };
    }

    private async void Initialize(object sender, RoutedEventArgs e)
    {
        Root.Loaded -= Initialize;
        try
        {
            var (catalog, key, itemFilters, creatureFilters) = await Task.Run(() =>
            {
                var storage = new Catalog(DataDirectory);
                storage.Initialize();
                return (storage, storage.ConsoleKey(), storage.Filters(), storage.Filters(CatalogSection.Creatures));
            });
            if (_closed) return;
            _filters[CatalogSection.Items] = itemFilters;
            _filters[CatalogSection.Creatures] = creatureFilters;
            SetFilters(new BrowseState());
            if (_keys.TryGetValue(key, out string? display))
            {
                _consoleKey = key;
                KeyPicker.SelectedItem = display;
            }
            _catalog = catalog;
            RefreshPersonalPage();
            RefreshForm();
            await LoadItemsAsync();
        }
        catch (Exception ex) { Message("图鉴打开失败", ex.Message, InfoBarSeverity.Error); }
    }

    private void SetFilters(BrowseState view)
    {
        if (!_filters.TryGetValue(_section, out var options)) return;
        Category.ItemsSource = options.Categories.Prepend("全部分类").ToArray();
        Origin.ItemsSource = options.Sources.Prepend("全部来源").ToArray();
        Category.SelectedIndex = options.Categories.IndexOf(view.Category) + 1;
        Origin.SelectedIndex = options.Sources.IndexOf(view.Source) + 1;
    }

    private async void LibraryChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs e)
    {
        if (!_ready || _switching) return;
        ShowCurrentPage();
        if (sender.SelectedItem != ItemTab && sender.SelectedItem != CreatureTab) return;
        var next = sender.SelectedItem == CreatureTab ? CatalogSection.Creatures : CatalogSection.Items;
        if (_section == next) return;
        RememberView();
        SetCatalogView(next, _views.GetValueOrDefault(next) ?? new BrowseState());
        await LoadItemsAsync();
    }

    private void ShowCurrentPage()
    {
        var tab = LibraryPicker.SelectedItem;
        Workspace.Visibility = CountText.Visibility = ToVisibility(tab == ItemTab || tab == CreatureTab);
        NewModItem.Visibility = ToVisibility(tab == ItemTab);
        AdminPage.Visibility = ToVisibility(tab == CommandsTab);
        SavedPage.Visibility = ToVisibility(tab == SavedTab);
        KitPage.Visibility = ToVisibility(tab == KitsTab);
        PlacesPage.Visibility = ToVisibility(tab == PlacesTab);
        RefreshPersonalPage();
    }

    private void RememberView() =>
        _views[_section] = new BrowseState(Search.Text, Category.SelectedItem as string ?? "",
            Origin.SelectedItem as string ?? "", _page, _selected?.Path ?? _restoringView?.SelectedPath,
            SelectedSaddle?.Path ?? _restoringView?.SaddlePath);

    private void SetCatalogView(CatalogSection next, BrowseState view)
    {
        _switching = true;
        try
        {
            _section = next;
            _restoringView = view;
            _page = view.Page;
            _pageCount = 1;
            ItemsGrid.ItemsSource = null;
            SetFilters(view);
            Search.Text = view.Query;
            CountText.Text = "";
            Pager.Visibility = EmptyResults.Visibility = Visibility.Collapsed;
            bool creatures = next == CatalogSection.Creatures;
            DetailTitle.Text = creatures ? "召唤生物" : "生成物品";
            EmptyDetail.Text = creatures ? "从生物图鉴选择要召唤的生物。" : "从物品库选择一个物品。";
            EmptyResults.Text = creatures ? "没有匹配的生物" : "没有匹配的物品";
            Generate.Content = creatures ? "召唤" : "生成";
            SelectItem(null);
        }
        finally { _switching = false; }
    }

    private void WorkspaceResized(object sender, SizeChangedEventArgs e)
    {
        bool compact = e.NewSize.Width < 810;
        if (compact == _compact) return;
        _compact = compact;
        DetailColumn.Width = new(compact ? 0 : 300);
        DetailRow.Height = compact ? new GridLength(0.9, GridUnitType.Star) : new GridLength(0);
        Grid.SetColumn(Details, compact ? 0 : 1);
        Grid.SetRow(Details, compact ? 1 : 0);
    }

    private async Task LoadItemsAsync(bool debounce = false)
    {
        if (!_ready || _catalog is null || _switching) return;
        int version = ++_searchVersion;
        var filters = ReadFilters();
        _requestedFilters = filters;
        var (section, query, category, source) = filters;
        int page = _page;
        try
        {
            if (debounce) await Task.Delay(140);
            if (_closed || version != _searchVersion) return;
            var result = await Task.Run(() => _catalog.Search(section, query, category, page, source));
            if (_closed || version != _searchVersion) return;
            _bindingItems = true;
            var retained = result.Items.FirstOrDefault(i => i.Path == (_selected?.Path ?? _restoringView?.SelectedPath));
            ItemsGrid.ItemsSource = result.Items;
            ItemsGrid.SelectedItem = retained;
            _bindingItems = false;
            SelectItem(retained, _restoringView);
            _restoringView = null;
            CountText.Text = section == CatalogSection.Creatures ? $"{result.Total} 条生物蓝图" : $"{result.Total} 种物品";
            EmptyResults.Visibility = result.Total == 0 ? Visibility.Visible : Visibility.Collapsed;
            _pageCount = Math.Max(1, (result.Total + Catalog.PageSize - 1) / Catalog.PageSize);
            PageLabel.Text = $"{page + 1} / {_pageCount}";
            Pager.Visibility = _pageCount > 1 ? Visibility.Visible : Visibility.Collapsed;
            Previous.IsEnabled = page > 0;
            Next.IsEnabled = page + 1 < _pageCount;
        }
        catch (Exception ex) { _bindingItems = false; Message("搜索失败", ex.Message, InfoBarSeverity.Error); }
    }

    private (CatalogSection, string, string, string) ReadFilters() => (_section, Search.Text.Trim(),
        Category.SelectedIndex > 0 ? (string)Category.SelectedItem : "", Origin.SelectedIndex > 0 ? (string)Origin.SelectedItem : "");

    private async Task FiltersChangedAsync(bool debounce)
    {
        if (!_ready || _switching || _catalog == null || _requestedFilters == ReadFilters()) return;
        _page = 0;
        _pageCount = 1;
        await LoadItemsAsync(debounce);
    }

    private async void SearchChanged(object sender, TextChangedEventArgs e) => await FiltersChangedAsync(true);
    private async void FilterChanged(object sender, SelectionChangedEventArgs e) => await FiltersChangedAsync(false);
    private async void PreviousClicked(object sender, RoutedEventArgs e) { if (_page > 0) { _page--; await LoadItemsAsync(); } }
    private async void NextClicked(object sender, RoutedEventArgs e) { if (_page + 1 < _pageCount) { _page++; await LoadItemsAsync(); } }
    private void ItemSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_ready && !_bindingItems && !_switching) SelectItem(ItemsGrid.SelectedItem as CatalogEntry);
    }

    private void SelectItem(CatalogEntry? item, BrowseState? restore = null)
    {
        var previous = _selected;
        _selected = item;
        EmptyDetail.Visibility = item is null ? Visibility.Visible : Visibility.Collapsed;
        Form.Visibility = item is null ? Visibility.Collapsed : Visibility.Visible;
        var inventory = item as ArkItem;
        QuantityOptions.Visibility = inventory != null ? Visibility.Visible : Visibility.Collapsed;
        EquipmentOptions.Visibility = inventory is { Equipment: true } or { CanBlueprint: true } ? Visibility.Visible : Visibility.Collapsed;
        AddKitItem.Visibility = ToVisibility(inventory != null);
        EditModItem.Visibility = ToVisibility(inventory?.IsCustom == true);
        Quality.Visibility = inventory?.Equipment == true ? Visibility.Visible : Visibility.Collapsed;
        Blueprint.Visibility = inventory?.CanBlueprint == true ? Visibility.Visible : Visibility.Collapsed;
        CreatureOptions.Visibility = item is ArkCreature ? Visibility.Visible : Visibility.Collapsed;
        PortraitPaper.Visibility = CreatureOptions.Visibility;
        if (previous?.Path != item?.Path && (previous is ArkCreature || item is ArkCreature))
            SetSaddles(item as ArkCreature, restore?.SaddlePath);
        if (item is not null)
        {
            ItemName.Text = item.Name;
            EnglishName.Text = item.English;
            SourceLabel.Text = item.OriginLabel;
            if (item is ArkCreature) CreatureClass.Text = item.ClassName + "_C";
            ToolTipService.SetToolTip(DetailImage, item.IconHint);
            if (previous?.Path != item.Path)
            {
                DetailImage.Source = new BitmapImage { DecodePixelWidth = 120, UriSource = item.ImageUri };
                if (inventory != null && restore?.SelectedPath != item.Path)
                {
                    Blueprint.IsChecked = false;
                    Quality.Text = "0";
                }
                if (item is ArkCreature && restore?.SelectedPath != item.Path)
                    foreach (var field in _statInputs.Values) field.Text = "";
            }
        }
        else DetailImage.Source = null;
        RefreshForm();
    }

    private string? SelectedCommand(out string problem)
    {
        if (_selected is ArkItem item)
            return item.MakeCommand(CurrentItem(), ItemRecipient.Text.Trim(), out problem);
        if (_selected is ArkCreature creature)
            return creature.MakeCommand(CurrentSummon(), out problem);
        problem = _section == CatalogSection.Creatures ? "请选择生物" : "请选择物品";
        return null;
    }

    private void RefreshForm()
    {
        if (!_ready || _closed) return;
        var command = SelectedCommand(out var problem);
        Preview.Text = command ?? "—";
        if (_section == CatalogSection.Items) Generate.Content = ItemRecipient.Text.Trim().Length == 0 ? "生成" : "发给玩家";
        Submit.IsEnabled = !_busy && Password.Password.Length > 0;
        ConnectSolo.IsEnabled = !_busy;
        Generate.IsEnabled = !_busy && command is not null && _authorized is not null;
        AdvancedSummon.Visibility = ToVisibility(TamedMode.IsChecked == true);
        ClearSaddle.IsEnabled = SaddleQuality.IsEnabled = SelectedSaddle != null;
        CopyCatalog.IsEnabled = command != null;
        FavoriteCatalog.IsEnabled = _catalog != null && command != null;
        AddKitItem.IsEnabled = !_busy && _catalog != null && _selected is ArkItem item && item.MakeCommand(CurrentItem(), "", out _) != null;
        NewModItem.IsEnabled = _catalog != null;
        RefreshPersonalButtons();
        AdminPage.SetAccess(_authorized is not null, _busy);
        KeyPicker.IsEnabled = !_busy;
        ActionHint.Text = _busy ? "正在与游戏控制台交互…" : command is null ? problem :
            _authorized is null ? $"连接单人游戏或提交服务器密码后即可{Generate.Content}" :
            _section == CatalogSection.Creatures ? "在当前角色前方召唤一只生物" : $"收件人：{RecipientLabel(ItemRecipient.Text.Trim())}";
    }

    private void QuantityPreset(object sender, RoutedEventArgs e) => Quantity.Text = ((Button)sender).Tag.ToString();
    private void FormChanged(object sender, TextChangedEventArgs e) => RefreshForm();
    private void BlueprintChanged(object sender, RoutedEventArgs e) => RefreshForm();
    private void SpawnModeChanged(object sender, RoutedEventArgs e) => RefreshForm();
    private void PasswordSettingsChanged(object sender, RoutedEventArgs e)
    {
        if (!_ready || _closed) return;
        RefreshForm();
        string? password = RememberPassword.IsChecked == true ? Password.Password : null;
        if (password == _savedPassword) return;
        try
        {
            _passwordStore.Save(password);
            _savedPassword = password;
        }
        catch (Exception ex)
        {
            RememberPassword.IsChecked = _savedPassword is not null;
            Message(password is null ? "未能删除已记住的密码" : "未能保存当前密码", ex.Message, InfoBarSeverity.Warning);
        }
    }

    private void PasswordKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter && Submit.IsEnabled) { e.Handled = true; SubmitClicked(sender, e); }
    }
    private void KeyChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || KeyPicker.SelectedItem is not string name) return;
        _consoleKey = _keys.First(k => k.Value == name).Key;
        try { _catalog?.ConsoleKey(_consoleKey); }
        catch (Exception ex) { Message("按键仅对本次运行生效", ex.Message, InfoBarSeverity.Warning); }
    }

    private void ClearSession()
    {
        _authorized?.Dispose();
        _authorized = null;
        _sessionTimer.Stop();
    }

    private void SessionTick(object? sender, object e)
    {
        if (_busy || _authorized is null || _authorized.IsAlive) return;
        ClearSession();
        AuthStatus.Text = "游戏已退出，请重新连接";
        AuthDot.Opacity = 0.45;
        RefreshForm();
    }

    private async void SubmitClicked(object sender, RoutedEventArgs e) => await ConnectGameAsync(false);
    private async void ConnectSoloClicked(object sender, RoutedEventArgs e) => await ConnectGameAsync(true);

    private async Task ConnectGameAsync(bool solo)
    {
        if (_busy || !solo && !Submit.IsEnabled) return;
        var password = solo ? "" : Password.Password;
        if (password.Any(ch => char.IsControl(ch) || ch == '|'))
        {
            Message("密码中包含命令分隔符", "游戏控制台使用单行命令，请核对密码中的换行或竖线。", InfoBarSeverity.Warning);
            return;
        }
        _busy = true;
        Password.IsEnabled = false;
        ClearSession();
        AuthDot.Opacity = 0.45;
        AuthStatus.Text = solo ? "正在连接单人游戏…" : "正在提交管理员密码…";
        Notice.IsOpen = false;
        RefreshForm();
        GameWindow? target = null;
        try
        {
            target = GameWindow.Find();
            if (!solo) await ConsoleSender.SendAsync(target, _consoleKey, "enablecheats " + password, _lifetime.Token);
            if (_closed) return;
            if (!target.IsAlive) throw new InvalidOperationException("游戏已退出，请重新连接。");
            _authorized = target;
            target = null;
            AuthStatus.Text = solo ? "已连接单人游戏" : "授权命令已发送";
            AuthDot.Opacity = 1;
            _sessionTimer.Start();
            if (_authorized.IsForeground) Native.SetForegroundWindow(WindowNative.GetWindowHandle(this));
        }
        catch (OperationCanceledException) when (_closed) { }
        catch (Exception ex) when (!_closed)
        {
            AuthStatus.Text = "等待连接游戏";
            Message(solo ? "单人游戏未连接" : "授权命令未完成", ex.Message, InfoBarSeverity.Warning);
        }
        finally
        {
            target?.Dispose();
            _busy = false;
            if (!_closed) Password.IsEnabled = true;
            if (_closed) ClearSession();
            RefreshForm();
        }
    }

    private async void GenerateClicked(object sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        var command = SelectedCommand(out _);
        if (command is null) return;
        bool creature = _selected is ArkCreature;
        string action = creature ? "召唤命令" : "物品命令";
        string summary = CatalogLabel();
        await SendGameCommandAsync(command, action, summary, CatalogSpec());
    }

    private async void RunAdminAction(AdminAction action, ActionSpec spec)
    {
        if (_closed || _busy || _reviewingAdminAction || _authorized is null) return;
        if (action.Confirm)
        {
            var target = _authorized;
            var dialog = new ContentDialog
            {
                XamlRoot = Root.XamlRoot,
                Title = $"确认{action.Label}？",
                Content = new TextBlock { Text = action.ConsoleText, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true },
                PrimaryButtonText = "确认执行", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Close
            };
            _reviewingAdminAction = true;
            try
            {
                if (await dialog.ShowAsync() != ContentDialogResult.Primary || !ReferenceEquals(_authorized, target)) return;
            }
            catch (Exception ex)
            {
                if (!_closed) Message("无法显示命令确认", ex.Message, InfoBarSeverity.Warning);
                return;
            }
            finally { _reviewingAdminAction = false; }
        }
        await SendGameCommandAsync(action.ConsoleText, "管理员命令", AdminCommandsView.ActionLabel(action), spec);
    }

    private async Task SendGameCommandAsync(string command, string action, string summary, ActionSpec? spec = null)
    {
        bool sent = await WithGameAsync(action, (target, token) => ConsoleSender.SendAsync(target, _consoleKey, command, token));
        if (!sent) return;
        Message($"{action}已发送", summary, InfoBarSeverity.Success);
        if (spec != null) RecordRecent(summary, spec);
    }

    private async Task<bool> WithGameAsync(string action, Func<GameWindow, CancellationToken, Task> work)
    {
        if (_closed || _busy) return false;
        SessionTick(null, EventArgs.Empty);
        var target = _authorized;
        if (target is null) return false;
        _busy = true;
        Notice.IsOpen = false;
        RefreshForm();
        try
        {
            await work(target, _lifetime.Token);
            return !_closed;
        }
        catch (OperationCanceledException) when (_closed) { }
        catch (Exception ex) { if (!_closed) Message($"{action}未完成", ex.Message, InfoBarSeverity.Warning); }
        finally
        {
            _busy = false;
            if (_closed) ClearSession(); else SessionTick(null, EventArgs.Empty);
            RefreshForm();
        }
        return false;
    }

    private void Message(string title, string detail, InfoBarSeverity severity)
    {
        if (_closed) return;
        Notice.Title = title;
        Notice.Message = detail;
        Notice.Severity = severity;
        Notice.IsOpen = true;
    }
}
