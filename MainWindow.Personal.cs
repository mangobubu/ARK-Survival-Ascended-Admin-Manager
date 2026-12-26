using ArkAdmin.Data;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Clipboard = System.Windows.Clipboard;

namespace ArkAdmin;

public sealed partial class MainWindow
{
    private readonly Dictionary<string, TextBox> _statInputs = new();

    private static Visibility ToVisibility(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    private void InitializeStatEditors()
    {
        foreach (var (key, label) in SummonOptions.Stats)
        {
            var field = new TextBox { Header = label + "加点", PlaceholderText = "0" };
            AutomationProperties.SetAutomationId(field, "Points_" + key);
            field.TextChanged += FormChanged;
            _statInputs.Add(key, field);
            StatFields.Children.Add(field);
        }
    }

    private void SetSaddles(ArkCreature? creature, string? selectedPath)
    {
        var options = creature == null ? [] : _catalog!.SaddlesFor(creature);
        SaddlePicker.ItemsSource = options;
        SaddlePicker.IsEnabled = options.Count > 0;
        SaddlePicker.PlaceholderText = options.Count > 0 ? "不配鞍" : "暂无适用鞍具";
        SaddlePicker.SelectedItem = options.FirstOrDefault(item => item.Path == selectedPath);
        if (creature != null && SelectedSaddle == null) SaddleQuality.Text = "0";
    }

    private ArkItem? SelectedSaddle => SaddlePicker.SelectedItem as ArkItem;
    private void SaddleChanged(object sender, SelectionChangedEventArgs e) => RefreshForm();
    private void ClearSaddleClicked(object sender, RoutedEventArgs e) => SaddlePicker.SelectedIndex = -1;

    private ItemOptions CurrentItem() => new(Quantity.Text.Trim(), _selected is ArkItem { Equipment: true } ? Quality.Text.Trim() : "0",
        _selected is ArkItem { CanBlueprint: true } && Blueprint.IsChecked == true);

    private SummonOptions CurrentSummon()
    {
        bool tamed = TamedMode.IsChecked == true;
        var points = _statInputs.Where(p => tamed && !string.IsNullOrWhiteSpace(p.Value.Text))
            .ToDictionary(p => p.Key, p => p.Value.Text.Trim());
        var saddle = tamed ? SelectedSaddle : null;
        return new(CreatureLevel.Text.Trim(), SpawnDistance.Text.Trim(), tamed, saddle?.Path ?? "",
            saddle == null ? "0" : SaddleQuality.Text.Trim(), points.Count == 0 ? null : points);
    }

    private ActionSpec CatalogSpec() => _selected switch
    {
        ArkItem item => new(SavedKind.Item, item.Path, Item: CurrentItem(), Recipient: ItemRecipient.Text.Trim()),
        ArkCreature creature => new(SavedKind.Creature, creature.Path, Creature: CurrentSummon()),
        _ => throw new InvalidOperationException("请先选择图鉴条目。")
    };

    private string CatalogLabel() => _selected is ArkItem
        ? _selected.Name + " × " + Quantity.Text.Trim() + (CurrentItem().Blueprint ? " · 制作蓝图" : "") +
            (ItemRecipient.Text.Trim().Length > 0 ? " → 角色 " + ItemRecipient.Text.Trim() : "")
        : $"{_selected?.Name} · {(TamedMode.IsChecked == true ? "已驯服" : "野生")} · {CreatureLevel.Text.Trim()} 级";

    private void CopyCatalogClicked(object sender, RoutedEventArgs e)
    {
        if (SelectedCommand(out _) is { } text) CopyText(text, CatalogLabel(), CatalogSpec());
    }

    private void CopyText(string text, string label, ActionSpec spec)
    {
        try
        {
            Clipboard.SetText(text);
            Message("指令已复制", label, InfoBarSeverity.Success);
            RecordRecent(label, spec);
        }
        catch (Exception ex) { Message("复制未完成", ex.Message, InfoBarSeverity.Warning); }
    }

    private void RecordRecent(string name, ActionSpec spec)
    {
        try { _catalog?.SaveAction(name, spec, recent: true); }
        catch (Exception ex) { Message("最近使用记录未保存", ex.Message, InfoBarSeverity.Warning); }
    }

    private async Task UiAsync(Func<Task> work)
    {
        try { await work(); }
        catch (Exception ex) { if (!_closed) Message("操作未完成", ex.Message, InfoBarSeverity.Warning); }
    }

    private static TextBox Field(string header, string value = "", string placeholder = "") =>
        new() { Header = header, Text = value, PlaceholderText = placeholder, HorizontalAlignment = HorizontalAlignment.Stretch };

    private async Task<bool> FormDialog(string title, string button, Panel fields, Action save)
    {
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        fields.Children.Add(error);
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot, Title = title, PrimaryButtonText = button, CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            Content = new ScrollViewer { Content = fields, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, MaxHeight = Math.Max(130, Root.ActualHeight * 0.56) }
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            try { save(); }
            catch (Exception ex)
            {
                error.Text = ex.Message;
                error.Visibility = Visibility.Visible;
                args.Cancel = true;
                error.StartBringIntoView();
            }
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private async Task<bool> ConfirmDialog(string title, string message, string button)
    {
        var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, Title = title, Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = button, CloseButtonText = "取消", DefaultButton = ContentDialogButton.Close };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private void FavoriteCatalogClicked(object sender, RoutedEventArgs e)
    {
        if (SelectedCommand(out _) != null) FavoriteRequested(CatalogLabel(), CatalogSpec());
    }

    private async void FavoriteRequested(string label, ActionSpec spec) => await UiAsync(async () =>
    {
        if (_catalog == null) return;
        var name = Field("收藏名称", label);
        var fields = new StackPanel { Spacing = 8, Children = { name } };
        if (await FormDialog("收藏当前操作", "保存", fields, () => _catalog.SaveAction(name.Text, spec)))
            Message("已加入收藏", name.Text.Trim(), InfoBarSeverity.Success);
    });

    private void RefreshPersonalPage()
    {
        if (!_ready || _catalog == null) return;
        try
        {
            var tab = LibraryPicker.SelectedItem;
            if (tab == SavedTab) RefreshSaved();
            if (tab == KitsTab) RefreshKits();
            if (tab == PlacesTab) RefreshPlaces();
            RefreshPersonalButtons();
        }
        catch (Exception ex) { Message("读取个人数据失败", ex.Message, InfoBarSeverity.Warning); }
    }

    private void RefreshPersonalButtons()
    {
        if (!_ready || _closed) return;
        bool saved = SavedList.SelectedItem is SavedEntry;
        LoadSaved.IsEnabled = DeleteSaved.IsEnabled = PinRecent.IsEnabled = saved;
        PinRecent.Visibility = ToVisibility(SavedScope.SelectedIndex == 1);
        bool place = PlacesList.SelectedItem is Waypoint;
        Travel.IsEnabled = place && _authorized != null && !_busy;
        EditPlace.IsEnabled = RemovePlace.IsEnabled = place && !_busy;
        NewPlace.IsEnabled = _catalog != null && !_busy;
        CapturePlace.IsEnabled = NewPlace.IsEnabled && _authorized != null;
        RefreshKitButtons();
    }

    private void PersonalSelectionChanged(object sender, SelectionChangedEventArgs e) => RefreshPersonalButtons();
    private void SavedScopeChanged(object sender, SelectionChangedEventArgs e) { if (_ready) RefreshPersonalPage(); }

    private void RefreshSaved()
    {
        bool recent = SavedScope.SelectedIndex == 1;
        long? selected = (SavedList.SelectedItem as SavedEntry)?.Id;
        var rows = _catalog!.Saved(recent);
        SavedList.ItemsSource = rows;
        SavedList.SelectedItem = rows.FirstOrDefault(r => r.Id == selected);
        SavedEmpty.Text = recent ? "复制或发送过的操作会显示在这里。" : "在物品、生物或管理员命令的指令预览旁点击「收藏」。";
        SavedEmpty.Visibility = ToVisibility(rows.Count == 0);
    }

    private void PinRecentClicked(object sender, RoutedEventArgs e)
    {
        if (SavedList.SelectedItem is SavedEntry entry) FavoriteRequested(entry.Name, entry.Action);
    }

    private async void DeleteSavedClicked(object sender, RoutedEventArgs e) => await UiAsync(async () =>
    {
        if (SavedList.SelectedItem is not SavedEntry entry || !await ConfirmDialog("移除这条记录？", entry.Name, "移除")) return;
        _catalog!.RemoveSaved(entry.Id);
        RefreshPersonalPage();
    });

    private async void LoadSavedClicked(object sender, RoutedEventArgs e) => await UiAsync(RestoreSelected);
    private async void SavedDoubleTapped(object sender, DoubleTappedRoutedEventArgs e) => await UiAsync(RestoreSelected);

    private async Task RestoreSelected()
    {
        if (SavedList.SelectedItem is not SavedEntry entry) return;
        var spec = entry.Action;
        if (spec.Kind == SavedKind.Command)
        {
            LibraryPicker.SelectedItem = CommandsTab;
            AdminPage.Restore(spec);
        }
        else
        {
            await OpenCatalogEntry(spec.Kind == SavedKind.Item ? CatalogSection.Items : CatalogSection.Creatures,
                spec.Key, spec.Creature?.SaddlePath);
            if (spec.Item is { } item)
            {
                Quantity.Text = item.Quantity; Quality.Text = item.Quality; Blueprint.IsChecked = item.Blueprint; ItemRecipient.Text = spec.Recipient;
            }
            if (spec.Creature is { } creature)
            {
                WildMode.IsChecked = !creature.Tamed; TamedMode.IsChecked = creature.Tamed;
                CreatureLevel.Text = creature.Level; SpawnDistance.Text = creature.Distance;
                SaddleQuality.Text = SelectedSaddle == null ? "0" : creature.SaddleQuality;
                foreach (var (key, field) in _statInputs) field.Text = creature.Points?.GetValueOrDefault(key) ?? "";
                AdvancedSummon.IsExpanded = creature.Tamed && (SelectedSaddle != null || creature.Points?.Count > 0);
                if (creature.SaddlePath.Length > 0 && SelectedSaddle == null)
                {
                    RefreshForm();
                    Message("已载入其他参数", "原鞍具已移除或不适用于当前生物，已改为不配鞍。", InfoBarSeverity.Warning);
                    return;
                }
            }
        }
        RefreshForm();
        Message("参数已载入", entry.Name, InfoBarSeverity.Success);
    }

    private async Task OpenCatalogEntry(CatalogSection section, string path, string? saddlePath = null)
    {
        if (_section != section) RememberView();
        _switching = true;
        try { LibraryPicker.SelectedItem = section == CatalogSection.Items ? ItemTab : CreatureTab; }
        finally { _switching = false; }
        ShowCurrentPage();
        SetCatalogView(section, new BrowseState(Query: path, SelectedPath: path, SaddlePath: saddlePath));
        await LoadItemsAsync();
        if (_selected?.Path != path) throw new InvalidOperationException("此蓝图已从目录移除，或当前选择已更改。");
    }

    private async void NewModClicked(object sender, RoutedEventArgs e) => await UiAsync(() => EditModAsync(null));
    private async void EditModClicked(object sender, RoutedEventArgs e) => await UiAsync(() => EditModAsync(_selected as ArkItem));

    private async Task EditModAsync(ArkItem? item)
    {
        if (_catalog == null || item is { IsCustom: false }) return;
        var path = Field("物品蓝图路径", item?.Path ?? "", "/MyMod/Items/Tool.Tool");
        path.IsReadOnly = item != null;
        var name = Field("中文名", item?.Name ?? "");
        var category = Field("分类", item?.Category ?? "", "例如 鞍具、资源、工具");
        var mod = Field("模组名称", item?.Source.Replace("模组 · ", "", StringComparison.Ordinal) ?? "");
        var english = Field("英文名（可选）", item?.English ?? "");
        var alias = Field("搜索别名（可选）", item?.Alias ?? "", "鞍具可填生物蓝图类名，多个用 | 分隔");
        var equipment = new CheckBox { Content = "支持装备品质", IsChecked = item?.Equipment ?? false };
        var blueprint = new CheckBox { Content = "支持生成制作蓝图", IsChecked = item?.CanBlueprint ?? false };
        var fields = new StackPanel { Spacing = 8, Children = { name, path, category, mod, english, alias, equipment, blueprint } };
        ArkItem? saved = null;
        if (!await FormDialog(item == null ? "添加模组物品" : "编辑模组物品", "保存到物品库", fields, () =>
            saved = _catalog.SaveCustomItem(item?.Path, path.Text, name.Text, english.Text, category.Text, mod.Text, alias.Text,
                equipment.IsChecked == true, blueprint.IsChecked == true))) return;
        _filters[CatalogSection.Items] = _catalog.Filters();
        await OpenCatalogEntry(CatalogSection.Items, saved!.Path);
        Message("模组物品已保存", saved.Name, InfoBarSeverity.Success);
    }
}
