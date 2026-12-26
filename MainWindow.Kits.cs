using ArkAdmin.Data;
using ArkAdmin.Game;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinRT.Interop;

namespace ArkAdmin;

public sealed partial class MainWindow
{
    private bool _bindingKits;
    private long? _kitId;
    private List<KitLine> _kitLines = [];
    private KitBatch? _batch;
    private CancellationTokenSource? _kitStop;

    // The named object exists until the last handle closes, including on process exit.
    private sealed class KitLease : IDisposable
    {
        private readonly Mutex _mutex;
        public KitLease(long id)
        {
            _mutex = new Mutex(false, $@"Local\ArkAscendedAdmin.Kit.{id}", out bool available);
            if (available) return;
            _mutex.Dispose();
            throw new InvalidOperationException("另一个工具窗口正在操作这个物资包。");
        }
        public void Dispose() => _mutex.Dispose();
    }

    private async void AddKitItemClicked(object sender, RoutedEventArgs e) => await UiAsync(async () =>
    {
        if (_catalog == null || _busy || _selected is not ArkItem item) return;
        var options = CurrentItem();
        if (item.MakeCommand(options, "", out _) == null) return;
        var kits = _catalog.Kits();
        var choose = new ComboBox { Header = "已有物资包", PlaceholderText = "选择已有物资包", HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = kits.Select(k => k.Name).ToArray(), Visibility = ToVisibility(kits.Count > 0) };
        var name = Field("物资包名称", kits.FirstOrDefault(k => k.Id == _kitId)?.Name ?? "", "输入新名称可创建物资包");
        choose.SelectionChanged += (_, _) => { if (choose.SelectedItem is string value) name.Text = value; };
        var fields = new StackPanel { Spacing = 8, Children = { new TextBlock { Text = new KitLine(0, item, options).Display, TextWrapping = TextWrapping.Wrap }, choose, name } };
        if (await FormDialog("加入物资包", "加入", fields, () => _kitId = _catalog.AddToKit(name.Text, item, options)))
            Message("已加入物资包", $"{name.Text.Trim()} · {item.Name} × {options.Quantity}", InfoBarSeverity.Success);
    });

    private void RefreshKits()
    {
        var kits = _catalog!.Kits();
        _bindingKits = true;
        try
        {
            KitPicker.ItemsSource = kits;
            KitPicker.SelectedItem = kits.FirstOrDefault(k => k.Id == _kitId) ?? kits.FirstOrDefault();
        }
        finally { _bindingKits = false; }
        LoadKit();
    }

    private void KitChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_bindingKits || !_ready || _catalog == null) return;
        try { LoadKit(); }
        catch (Exception ex) { Message("物资包读取失败", ex.Message, InfoBarSeverity.Warning); }
    }

    private void LoadKit()
    {
        _kitId = (KitPicker.SelectedItem as Kit)?.Id;
        _kitLines = _kitId is long kit ? _catalog!.KitLines(kit) : [];
        _batch = _kitId is long id ? _catalog!.LastBatch(id) : null;
        KitContents.ItemsSource = _kitLines;
        BatchContents.ItemsSource = _batch?.Steps;
        RefreshKitButtons();
    }

    private void RefreshKitButtons()
    {
        if (!_ready) return;
        bool running = _kitStop != null;
        bool progress = _batch != null;
        var uncertain = _batch?.Steps.FirstOrDefault(s => s.State == "sending");
        bool pending = _batch?.Steps.Any(s => s.State == "pending") == true;
        bool other = RecipientMode.SelectedIndex == 1;
        string error = "";
        if (!progress && other && _kitLines.Count > 0)
        {
            if (RecipientId.Text.Trim().Length == 0) error = "请填写收件人的游戏内角色 ID。";
            else _kitLines[0].Item.MakeCommand(_kitLines[0].Options, RecipientId.Text.Trim(), out error);
        }
        KitPicker.IsEnabled = !_busy;
        RecipientFields.Visibility = KitContents.Visibility = RemoveKitItem.Visibility = ToVisibility(!progress);
        RecipientId.Visibility = ToVisibility(other);
        DeleteKit.IsEnabled = _kitId != null && !_busy;
        RemoveKitItem.IsEnabled = KitContents.SelectedItem is KitLine && !_busy;
        BatchContents.Visibility = ToVisibility(progress);
        StopKit.Visibility = ToVisibility(running);
        ResetKit.Visibility = ToVisibility(progress && !running);
        ResetKit.IsEnabled = !_busy;
        ResolveKit.Visibility = ToVisibility(uncertain != null && !running);
        ResolveKit.IsEnabled = !_busy;
        KitEmpty.Visibility = ToVisibility(!progress && _kitLines.Count == 0);
        SendKit.Content = progress ? "继续发送" : "发放物资包";
        SendKit.IsEnabled = !_busy && _authorized != null && (progress ? pending && uncertain == null : _kitLines.Count > 0 && error.Length == 0);
        if (_batch != null)
        {
            int sent = _batch.Steps.Count(s => s.State == "sent");
            KitStatus.Text = $"收件人：{RecipientLabel(_batch.Recipient)}　已发送 {sent} / {_batch.Steps.Count}" +
                (uncertain != null && !running ? "　请先在游戏中核对中断项。" : "");
            ResetKit.Content = sent == _batch.Steps.Count ? "准备再次发放" : "结束本轮";
        }
        else KitStatus.Text = error.Length > 0 ? error : _kitLines.Count == 0 ? "" :
            _authorized == null ? "连接单人游戏或提交服务器密码后即可发放。" : $"共 {_kitLines.Count} 项";
    }

    private static string RecipientLabel(string id) => id.Length == 0 ? "自己" : $"角色 {id}";
    private void RecipientChanged(object sender, SelectionChangedEventArgs e) => RefreshKitButtons();
    private void RecipientTextChanged(object sender, TextChangedEventArgs e) => RefreshKitButtons();
    private void StopKitClicked(object sender, RoutedEventArgs e) => _kitStop?.Cancel();

    private async void SendKitClicked(object sender, RoutedEventArgs e) => await UiAsync(async () =>
    {
        if (!SendKit.IsEnabled || _catalog == null || KitPicker.SelectedItem is not Kit kit) return;
        var session = _authorized;
        using var lease = new KitLease(kit.Id);
        var existing = _catalog.LastBatch(kit.Id);
        if (existing?.Id != _batch?.Id) { LoadKit(); throw new InvalidOperationException("本轮记录已改变，请核对后继续。"); }
        string recipient = existing?.Recipient ?? (RecipientMode.SelectedIndex == 1 ? RecipientId.Text.Trim() : "");
        var reviewed = _kitLines.ToList();
        if (existing == null && !await ConfirmDialog($"发放「{kit.Name}」？",
            $"收件人：{RecipientLabel(recipient)}\n" + string.Join("\n", reviewed.Select(l => l.Display)), "逐项发送")) return;
        if (!ReferenceEquals(session, _authorized) || _kitId != kit.Id) return;
        bool complete = await WithGameAsync("物资包发送", async (target, token) =>
        {
            if (existing == null) _catalog.StartBatch(kit.Id, recipient, reviewed);
            var batch = _catalog.LastBatch(kit.Id) ?? throw new InvalidOperationException("找不到本轮发放记录。");
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
            _kitStop = stop;
            try
            {
                LoadKit();
                foreach (var step in batch.Steps.Where(s => s.State != "sent"))
                {
                    stop.Token.ThrowIfCancellationRequested();
                    KitStatus.Text = $"收件人：{RecipientLabel(recipient)}　正在发送 {step.Label}";
                    await ConsoleSender.SendAsync(target, _consoleKey, step.Command, stop.Token, () =>
                    {
                        // Reserve after console detection, immediately before the final keyboard input.
                        if (!_catalog.ReserveStep(step.Id)) throw new InvalidOperationException("请先在游戏中核对中断项。");
                    });
                    _catalog.ResolveStep(step.Id, true);
                    if (!_closed) LoadKit();
                }
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                throw new InvalidOperationException("已停止发送，可在物资包页面查看逐项进度。");
            }
            finally
            {
                _kitStop = null;
                if (!_closed)
                {
                    LoadKit();
                    if (target.IsForeground) Native.SetForegroundWindow(WindowNative.GetWindowHandle(this));
                }
            }
        });
        if (complete) Message("物资包指令已全部发送", $"{kit.Name} · {RecipientLabel(recipient)}", InfoBarSeverity.Success);
    });

    private async void ResolveKitClicked(object sender, RoutedEventArgs e) => await UiAsync(async () =>
    {
        if (_busy || _kitId is not long kit || _batch?.Steps.FirstOrDefault(s => s.State == "sending") is not { } step) return;
        using var lease = new KitLease(kit);
        var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, Title = "核对中断项", Content = $"{step.Label}\n请查看收件人背包，再选择这项的状态。",
            PrimaryButtonText = "已收到，跳过此项", SecondaryButtonText = "未收到，设为待发", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Close };
        var result = await dialog.ShowAsync();
        if (result != ContentDialogResult.None) _catalog!.ResolveStep(step.Id, result == ContentDialogResult.Primary);
        LoadKit();
    });

    private async void ResetKitClicked(object sender, RoutedEventArgs e) => await UiAsync(async () =>
    {
        if (_busy || _kitId is not long kit || _batch is not { } batch) return;
        using var lease = new KitLease(kit);
        if (batch.Steps.Any(s => s.State != "sent") &&
            !await ConfirmDialog("结束本轮发放？", "本轮进度将被清除，已发送的物品留在游戏中。", "结束本轮")) return;
        _catalog!.CloseBatch(batch.Id);
        LoadKit();
    });

    private async void RemoveKitItemClicked(object sender, RoutedEventArgs e) => await UiAsync(() =>
    {
        if (_kitId is long kit && KitContents.SelectedItem is KitLine line && !_busy)
        {
            using var lease = new KitLease(kit);
            _catalog!.RemoveKitLine(line.Id);
            LoadKit();
        }
        return Task.CompletedTask;
    });

    private async void DeleteKitClicked(object sender, RoutedEventArgs e) => await UiAsync(async () =>
    {
        if (_busy || KitPicker.SelectedItem is not Kit kit) return;
        using var lease = new KitLease(kit.Id);
        if (!await ConfirmDialog($"删除「{kit.Name}」？", "物资包清单和本轮发送记录将一并移除。", "删除")) return;
        _catalog!.RemoveKit(kit.Id);
        RefreshKits();
    });
}
