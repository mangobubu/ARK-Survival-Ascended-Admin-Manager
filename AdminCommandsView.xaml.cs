using ArkAdmin.Data;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace ArkAdmin;

public sealed partial class AdminCommandsView : UserControl
{
    private readonly Dictionary<string, string[]> _drafts = new(StringComparer.OrdinalIgnoreCase);
    private bool _authorized, _busy, _initialized, _filtering, _compact;
    private (string Query, string? Category)? _appliedFilter;
    private AdminCommand? _selected;
    private string[] _values = [];
    internal event Action<AdminAction, ActionSpec>? ActionRequested;
    internal event Action<AdminAction, ActionSpec>? CopyRequested;
    internal event Action<string, ActionSpec>? FavoriteRequested;

    public AdminCommandsView()
    {
        InitializeComponent();
        CommandCategory.ItemsSource = AdminCommandCatalog.Categories.Prepend("全部分类").ToArray();
        CommandCategory.SelectedIndex = 0;
        _initialized = true;
        FilterCommands();
    }

    internal void SetAccess(bool authorized, bool busy)
    {
        if (_authorized == authorized && _busy == busy) return;
        _authorized = authorized;
        _busy = busy;
        RefreshAction();
        ((XamlUICommand)Resources["SendAction"]).NotifyCanExecuteChanged();
    }

    private void CanSendAction(XamlUICommand sender, CanExecuteRequestedEventArgs e) =>
        e.CanExecute = _authorized && !_busy && e.Parameter is AdminAction;

    private void SendAction(XamlUICommand sender, ExecuteRequestedEventArgs e)
    {
        if (_authorized && !_busy && e.Parameter is AdminAction action) ActionRequested?.Invoke(action, CurrentSpec(action));
    }

    private ActionSpec CurrentSpec(AdminAction action)
    {
        var command = _selected!;
        var preset = command.Presets.FirstOrDefault(p => command.Verb + " " + p.Arguments == action.Syntax);
        return new(SavedKind.Command, command.Verb, Arguments: _values.ToArray(), Preset: preset?.Arguments);
    }

    private AdminAction? ButtonAction(object sender) => ((Button)sender).Tag as AdminAction ?? ExecuteCommand.CommandParameter as AdminAction;

    private void CopyClicked(object sender, RoutedEventArgs e)
    {
        if (ButtonAction(sender) is { } action) CopyRequested?.Invoke(action, CurrentSpec(action));
    }

    private void FavoriteClicked(object sender, RoutedEventArgs e)
    {
        if (ButtonAction(sender) is { } action) FavoriteRequested?.Invoke(ActionLabel(action), CurrentSpec(action));
    }

    internal static string ActionLabel(AdminAction action) => action.Label + (action.Syntax.Contains(' ') ? " · " + action.Syntax : "");

    internal void Restore(ActionSpec spec)
    {
        var command = AdminCommandCatalog.All.FirstOrDefault(c => c.Verb.Equals(spec.Key, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("此命令已从目录移除。");
        if (command.Route == CommandRoute.Reference || spec.Arguments?.Length != command.Parameters.Length)
            throw new InvalidOperationException("此命令的参数已更新，请从命令页重新配置。");
        _drafts[command.Verb] = spec.Arguments.ToArray();
        CommandCategory.SelectedIndex = 0;
        CommandSearch.Text = command.Verb;
        FilterCommands();
        CommandList.SelectedItem = command;
        ShowSelected();
        if (spec.Preset != null)
        {
            var chosen = command.QuickActions.FirstOrDefault(a => a.Syntax == command.Verb + " " + spec.Preset)
                ?? throw new InvalidOperationException("此命令的预设已更新。");
            QuickActions.ItemsSource = command.QuickActions.OrderByDescending(a => a == chosen).ToArray();
            CommandHint.Text = $"已载入「{chosen.Label}」，可使用第一项操作。";
        }
    }

    private void SearchChanged(object sender, TextChangedEventArgs e) => FilterCommands();
    private void CategoryChanged(object sender, SelectionChangedEventArgs e) => FilterCommands();

    private void FilterCommands()
    {
        if (!_initialized) return;
        string? category = CommandCategory.SelectedIndex > 0 ? (string)CommandCategory.SelectedItem : null;
        var filter = (Query: CommandSearch.Text, Category: category);
        if (_appliedFilter == filter) return;
        _appliedFilter = filter;
        var matches = AdminCommandCatalog.Search(filter.Query, filter.Category);
        _filtering = true;
        try
        {
            CommandList.ItemsSource = matches;
            CommandList.SelectedItem = matches.FirstOrDefault();
        }
        finally { _filtering = false; }
        CommandCount.Text = $"{matches.Count} 条";
        ShowSelected();
    }

    private void CommandChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initialized && !_filtering) ShowSelected();
    }

    private void ShowSelected()
    {
        _selected = CommandList.SelectedItem as AdminCommand;
        var selected = _selected;
        ParameterEditors.Children.Clear();
        QuickActions.ItemsSource = selected?.QuickActions.ToArray();
        CommandTitle.Text = selected?.Label ?? "没有匹配的命令";
        CommandMeta.Text = selected is null ? "" : $"{selected.Context} · {selected.Verb}";
        ToolTipService.SetToolTip(CommandMeta, selected?.Owner);
        CommandDescription.Text = selected?.Description ?? "";
        CommandDescription.Visibility = CommandDescription.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        _values = [];
        if (selected is not null)
        {
            if (!_drafts.TryGetValue(selected.Verb, out var values))
            {
                values = Enumerable.Repeat("", selected.Parameters.Length).ToArray();
                _drafts.Add(selected.Verb, values);
            }
            _values = values;
            if (selected.Route != CommandRoute.Reference && selected.Presets.Length == 0)
            {
                for (int i = 0; i < selected.Parameters.Length; i++) AddEditor(selected, values, i);
            }
        }
        ParameterScroll.ChangeView(null, 0, null, true);
        RefreshAction();
    }

    private void AddEditor(AdminCommand command, string[] values, int index)
    {
        var parameter = command.Parameters[index];
        Control editor;
        void Changed(string text)
        {
            if (_selected != command) return;
            values[index] = text;
            RefreshAction();
        }
        if (parameter.Kind == ArgumentKind.Bool)
        {
            string prompt = parameter.Default is null ? "请选择" : $"使用游戏默认值（{parameter.Default}）";
            var choice = new ComboBox { Header = parameter.Header, ItemsSource = new[] { prompt, "是 (true)", "否 (false)" },
                HorizontalAlignment = HorizontalAlignment.Stretch, SelectedIndex = values[index] switch { "true" => 1, "false" => 2, _ => 0 } };
            choice.SelectionChanged += (_, _) => Changed(choice.SelectedIndex switch { 1 => "true", 2 => "false", _ => "" });
            editor = choice;
        }
        else
        {
            var text = new TextBox { Header = parameter.Header, Text = values[index], PlaceholderText = parameter.Placeholder };
            text.TextChanged += (_, _) => Changed(text.Text);
            editor = text;
        }
        ToolTipService.SetToolTip(editor, parameter.Default is null ? parameter.Key : $"{parameter.Key} · 游戏默认值 {parameter.Default}");
        AutomationProperties.SetName(editor, parameter.Header);
        AutomationProperties.SetAutomationId(editor, "Arg_" + parameter.Key);
        ParameterEditors.Children.Add(editor);
    }

    private void RefreshAction()
    {
        var selected = _selected;
        bool reference = selected?.Route == CommandRoute.Reference;
        bool presets = selected is { Presets.Length: > 0 } && !reference;
        bool form = selected != null && !reference && !presets;
        string problem = "";
        var action = form ? selected!.Prepare(_values, out problem) : null;
        CopyCommand.IsEnabled = FavoriteCommand.IsEnabled = action != null;
        ExecuteCommand.CommandParameter = action;
        ExecuteCommand.Content = selected?.Button ?? "执行命令";
        ExecuteCommand.Visibility = PreviewPanel.Visibility = form ? Visibility.Visible : Visibility.Collapsed;
        QuickActions.Visibility = presets ? Visibility.Visible : Visibility.Collapsed;
        PreviewTitle.Text = action is null ? "指令格式" : "指令预览";
        CommandPreview.Text = action?.ConsoleText ?? selected?.Format ?? "";
        if (selected is null) CommandHint.Text = "可以更换关键词或选择「全部分类」。";
        else if (reference) CommandHint.Text = selected.Owner;
        else if (_busy) CommandHint.Text = "正在与游戏控制台交互…";
        else if (problem.Length > 0) CommandHint.Text = problem;
        else CommandHint.Text = _authorized ? "点击动作按钮会将预览的指令发送到当前游戏控制台。" : "可复制或收藏指令。连接单人游戏或提交服务器密码后即可执行。";
    }

    private void LayoutResized(object sender, SizeChangedEventArgs e)
    {
        bool compact = e.NewSize.Width < 680;
        if (_compact == compact) return;
        _compact = compact;
        ListColumn.Width = compact ? new GridLength(1, GridUnitType.Star) : new GridLength(322);
        OptionsColumn.Width = compact ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        LowerRow.Height = compact ? new GridLength(1.5, GridUnitType.Star) : new GridLength(0);
        Grid.SetRow(ActionPanel, compact ? 1 : 0);
        Grid.SetColumn(ActionPanel, compact ? 0 : 1);
    }
}
