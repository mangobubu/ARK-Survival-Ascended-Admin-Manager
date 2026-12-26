using System.Runtime.InteropServices;
using ArkAdmin.Data;
using ArkAdmin.Game;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinRT.Interop;
using Clipboard = System.Windows.Clipboard;

namespace ArkAdmin;

public sealed partial class MainWindow
{
    private List<Waypoint> _places = [];
    private bool _bindingPlaces;
    private string? ServerFilter => ServerScope.SelectedIndex > 0 ? ServerScope.SelectedItem as string : null;
    private string? MapFilter => MapScope.SelectedIndex > 0 ? MapScope.SelectedItem as string : null;

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    private void RefreshPlaces(string? server = null, string? map = null, long? selected = null)
    {
        server ??= ServerFilter;
        map ??= MapFilter;
        selected ??= (PlacesList.SelectedItem as Waypoint)?.Id;
        _places = _catalog!.Waypoints();
        _bindingPlaces = true;
        try
        {
            SetScope(ServerScope, "全部服务器", _places.Select(p => p.Server), server);
            SetScope(MapScope, "全部地图", _places.Where(MatchesServer).Select(p => p.Map), map);
        }
        finally { _bindingPlaces = false; }
        ShowPlaces(selected);
    }

    private static void SetScope(ComboBox picker, string all, IEnumerable<string> values, string? value)
    {
        var options = values.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        picker.ItemsSource = options.Prepend(all).ToArray();
        picker.SelectedIndex = options.FindIndex(s => string.Equals(s, value, StringComparison.OrdinalIgnoreCase)) + 1;
    }

    private bool MatchesServer(Waypoint place) => ServerFilter == null || place.Server.Equals(ServerFilter, StringComparison.OrdinalIgnoreCase);

    private void ShowPlaces(long? selected = null)
    {
        var rows = _places.Where(p => MatchesServer(p) && (MapFilter == null || p.Map.Equals(MapFilter, StringComparison.OrdinalIgnoreCase))).ToList();
        PlacesList.ItemsSource = rows;
        PlacesList.SelectedItem = rows.FirstOrDefault(p => p.Id == selected);
        PlacesEmpty.Visibility = ToVisibility(rows.Count == 0);
        RefreshPersonalButtons();
    }

    private void ServerScopeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _bindingPlaces) return;
        _bindingPlaces = true;
        try { SetScope(MapScope, "全部地图", _places.Where(MatchesServer).Select(p => p.Map), null); }
        finally { _bindingPlaces = false; }
        ShowPlaces();
    }

    private void MapScopeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_ready && !_bindingPlaces) ShowPlaces();
    }

    private async void CapturePlaceClicked(object sender, RoutedEventArgs e) => await UiAsync(async () =>
    {
        WorldPosition? position = null;
        bool captured = await WithGameAsync("读取当前位置", async (target, token) =>
        {
            uint sequence = 0;
            await ConsoleSender.SendAsync(target, _consoleKey, "CopyCoordsToClipboard", token, () => sequence = GetClipboardSequenceNumber());
            for (int attempt = 0; attempt < 40; attempt++)
            {
                await Task.Delay(100, token);
                if (GetClipboardSequenceNumber() == sequence) continue;
                try
                {
                    position = WorldPosition.Parse(Clipboard.GetText());
                    if (target.IsForeground) Native.SetForegroundWindow(WindowNative.GetWindowHandle(this));
                    return;
                }
                catch (ExternalException) { /* The game may still own the open clipboard. */ }
                catch (ArgumentException) { /* Wait for a complete coordinate payload. */ }
            }
            throw new InvalidOperationException("未读到游戏新复制的世界坐标。可重试，或用「手动添加地点」填写 X Y Z。");
        });
        if (captured && position != null) await PlaceDialog(null, position.Coordinates);
    });

    private async void NewPlaceClicked(object sender, RoutedEventArgs e) => await UiAsync(() => PlaceDialog(null, ""));
    private async void EditPlaceClicked(object sender, RoutedEventArgs e) => await UiAsync(async () =>
    {
        if (PlacesList.SelectedItem is Waypoint place) await PlaceDialog(place, place.Position.Coordinates);
    });

    private async Task PlaceDialog(Waypoint? place, string coordinates)
    {
        var server = Field("服务器或单人存档", place?.Server ?? ServerFilter ?? "");
        var map = Field("地图", place?.Map ?? MapFilter ?? "", "例如 孤岛");
        var name = Field("地点名", place?.Name ?? "", "例如 主基地南门");
        var xyz = Field("世界坐标 X Y Z", coordinates, "-1200 2400 350");
        var fields = new StackPanel { Spacing = 8, Children = { name, server, map, xyz } };
        long id = 0;
        if (await FormDialog(place == null ? "保存地点" : "编辑地点", "保存", fields,
            () => id = _catalog!.SaveWaypoint(place?.Id, server.Text, map.Text, name.Text, xyz.Text)))
        {
            RefreshPlaces(server.Text.Trim(), map.Text.Trim(), id);
            Message("地点已保存", $"{server.Text.Trim()} / {map.Text.Trim()} · {name.Text.Trim()}", InfoBarSeverity.Success);
        }
    }

    private async void TravelClicked(object sender, RoutedEventArgs e)
    {
        if (PlacesList.SelectedItem is Waypoint place)
            await SendGameCommandAsync(place.Position.Command, "传送命令", $"{place.Server} / {place.Map} · {place.Name}");
    }

    private async void RemovePlaceClicked(object sender, RoutedEventArgs e) => await UiAsync(async () =>
    {
        if (PlacesList.SelectedItem is not Waypoint place || !await ConfirmDialog("删除此地点？", place.Display, "删除")) return;
        _catalog!.RemoveWaypoint(place.Id);
        RefreshPlaces();
    });
}
