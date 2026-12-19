using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using TKCode.Arc;
using TKCode.Arc.Icons.Lucide;
using yopet.Sdk;
using yopet.UI.Animation;
using yopet.UI.Components;
using yopet.Views;

namespace yopet.UI.Views;

/// <summary>统一设置中心，交互控件全部使用 Arc。</summary>
public sealed class UnifiedSettingsView : YopetPageView
{
    private string T(string key) =>
        _host.Localizer.Get($"Localization.SettingPlugin.{key}");

    private readonly IPluginHost _host;
    private readonly ThemePicker _themePicker;
    private readonly TKCode.Arc.Select _selector;
    private readonly ScrollViewer _contentScroll;
    private readonly StackPanel _content;
    private readonly TextBlock _status;
    private readonly TKCode.Arc.Button _saveButton;
    private readonly List<SectionItem> _sections = [];
    private readonly System.Collections.ObjectModel.ObservableCollection<SettingsGroupViewModel> _groups = [];
    private readonly ItemsControl _groupsHost;
    private readonly TKCode.Arc.EmptyState _empty;
    private readonly Dictionary<string, SettingsFieldBase> _fields = new(StringComparer.OrdinalIgnoreCase);

    private PluginConfigSection? _currentSection;
    private SectionItem? _currentItem;
    private bool _suppressSelection;

    public UnifiedSettingsView(IPluginHost host)
    {
        // 这个页面需要 IPluginHost 才能构造，所以不用 x:Class（Avalonia 要求 x:Class 有公共无参构造）。
        // 界面作为资源加载，命名控件通过 FindControl 取。
        var root = (Control)Avalonia.Markup.Xaml.AvaloniaXamlLoader.Load(
            new Uri("avares://yopet.UI/Views/UnifiedSettingsView.axaml"));
        Content = root;

        _host = host;
        var openWatch = System.Diagnostics.Stopwatch.StartNew();

        var themeId = _host.GetConfig("st_theme") ?? (_host.GetDarkTheme() ? "dark" : "light");
        _themePicker = new ThemePicker(ArcUi.ThemeChoices, themeId, OnThemeSelected);

        _selector = new TKCode.Arc.Select
        {
            Label = T("SelectPlugin"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            // 列表长时内部滚动：展开高度超过窗口会把弹层顶到窗口外面
            MaxDropDownHeight = yopet.UI.Theme.YopetLayout.DropDownMaxHeight,
            Size = TKCode.Arc.ControlSize.Small,
        };
        _selector.SelectionChanged += (_, _) => OnSectionChanged();

        _content = root.FindControl<StackPanel>("ContentPanel")!;
        _groupsHost = root.FindControl<ItemsControl>("GroupsHost")!;
        _groupsHost.ItemsSource = _groups;
        _empty = root.FindControl<TKCode.Arc.EmptyState>("EmptyHost")!;
        _contentScroll = root.FindControl<ScrollViewer>("ContentScroll")!;
        _status = root.FindControl<TextBlock>("StatusText")!;
        var selectorHost = root.FindControl<ContentControl>("SelectorHost")!;
        TKCode.Arc.ArcTokens.Bind(_status, TextBlock.ForegroundProperty,
            TKCode.Arc.DesignTokens.ArcDesignTokenKind.Danger);
        TKCode.Arc.ArcTokens.Bind(_status, TextBlock.FontSizeProperty,
            TKCode.Arc.DesignTokens.ArcDesignTokenKind.TypeSM);

        _saveButton = YopetActions.Primary(T("Save"));
        selectorHost.Content = _selector;

        _saveButton.Click += (_, _) => SaveCurrentSection(showStatus: true);
        _host.LanguageChanged += OnLanguageChanged;
        DetachedFromVisualTree += (_, _) =>
        {
            _host.LanguageChanged -= OnLanguageChanged;
            SaveCurrentSection(showStatus: false);
        };

        ReloadSections();

        openWatch.Stop();
        _host.Logger.Info($"[设置中心] 构造完成：{openWatch.ElapsedMilliseconds} ms，" +
                          $"配置页 {_sections.Count} 个");
    }

    private void ReloadSections(bool preserveSelection = false)
    {
        var selectedKey = preserveSelection ? _currentItem?.Section.Key : null;
        _sections.Clear();

        foreach (var section in _host.PluginConfigSections.Where(s => !s.HideFromSettings))
            _sections.Add(new SectionItem(section));

        var ordered = _sections
            .OrderByDescending(item => item.Section.Key == "setting")
            .ThenBy(item => item.Section.PluginName ?? "", StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(item => item.Section.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        _sections.Clear();
        _sections.AddRange(ordered);

        var defaultIndex = _sections.FindIndex(item => item.Section.Key == "setting");
        if (defaultIndex < 0 && _sections.Count > 0) defaultIndex = 0;

        var selectedIndex = string.IsNullOrEmpty(selectedKey)
            ? defaultIndex
            : _sections.FindIndex(item =>
                string.Equals(item.Section.Key, selectedKey, StringComparison.OrdinalIgnoreCase));
        if (selectedIndex < 0) selectedIndex = defaultIndex;

        _selector.IsEnabled = _sections.Count > 0;
        _suppressSelection = true;
        _selector.ItemsSource = _sections
            .Select(item => new SelectOption(item, item.Label)
            {
                Icon = Lucide.Geometry(item.Icon),
            })
            .ToArray();
        _selector.SelectedIndex = selectedIndex;
        _suppressSelection = false;

        if (selectedIndex < 0)
        {
            _currentItem = null;
            _currentSection = null;
            _groups.Clear();
            _empty.Title = T("NoSettings");
            _empty.IsVisible = true;
            _status.Text = "";
            return;
        }

        _currentItem = _sections[selectedIndex];
        RenderSection(_currentItem.Section);
    }

    private void OnLanguageChanged(object? sender, string cultureName)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (VisualRoot == null) return;
            // 标题由宿主外壳负责（ShowCustomViewAsync 传入），这里只重建内容
            _themePicker.RefreshLabels();
            _selector.Label = T("SelectPlugin");
            _saveButton.Content = T("Save");
            ReloadSections(preserveSelection: true);
        });
    }

    private void OnThemeSelected(ArcUi.ThemeChoice choice)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        _host.SetConfig("st_theme", choice.Id);
        ArcUi.ApplyTheme(choice.Id);
        var applyMs = watch.ElapsedMilliseconds;

        YopetActions.ApplyPrimary(_saveButton);
        watch.Stop();
        _host.Logger.Info($"[设置中心] 切换主题 {choice.Id}：应用 {applyMs} ms，总计 {watch.ElapsedMilliseconds} ms");
    }

    // ── IDialogPage：把底部操作与图标交给宿主外壳（宽高由基类提供默认规范）──
    public override Control? Actions => _saveButton;

    public override TKCode.Arc.Icons.Lucide.LucideIconKind? Icon => TKCode.Arc.Icons.Lucide.LucideIconKind.Settings;

    /// <summary>
    /// 固定高度：设置页内容多少不定，但窗口高度必须稳定 —— 太矮时第一个下拉框展开会超出窗口。
    /// </summary>
    protected override double PageHeight => yopet.UI.Theme.YopetLayout.DialogHeight;

    private void OnSectionChanged()
    {
        if (_suppressSelection) return;

        var index = _selector.SelectedIndex;
        if (index < 0 || index >= _sections.Count) return;

        var item = _sections[index];
        if (ReferenceEquals(item, _currentItem)) return;

        if (_currentSection != null && !SaveCurrentSection(showStatus: false))
        {
            _suppressSelection = true;
            _selector.SelectedIndex = _currentItem == null ? -1 : _sections.IndexOf(_currentItem);
            _suppressSelection = false;
            return;
        }

        _currentItem = item;
        RenderSection(item.Section, animate: true);
    }

    // 渲染风暴保护：真出现过「一秒内重建 1789 次」把 UI 线程锁死的情况
    private readonly System.Diagnostics.Stopwatch _renderBurst = System.Diagnostics.Stopwatch.StartNew();
    private int _renderCount;

    private void RenderSection(PluginConfigSection section, bool animate = false)
    {
        _renderCount++;
        if (_renderBurst.ElapsedMilliseconds > 1000)
        {
            _renderBurst.Restart();
            _renderCount = 0;
        }
        else if (_renderCount > 25)
        {
            _host.Logger.Error(
                $"[设置中心] 检测到渲染风暴（1 秒内 {_renderCount} 次），已中止：{section.Key}。" +
                "这通常意味着某个字段的回调又触发了整页重建。");
            return;
        }

        var renderWatch = System.Diagnostics.Stopwatch.StartNew();
        _currentSection = section;
        _fields.Clear();
        _groups.Clear();
        _empty.IsVisible = false;
        _status.Text = "";

        var fields = section.Fields
            .GroupBy(field => field.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        var rendered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var themeInserted = false;

        // 主题选择器紧跟动画速度那一项（和原来位置一致）
        void MaybeInsertTheme(SettingsGroupViewModel target, PluginConfigField field)
        {
            if (themeInserted
                || !string.Equals(section.Key, "setting", StringComparison.OrdinalIgnoreCase)
                || !string.Equals(field.Key, "st_anim_speed", StringComparison.OrdinalIgnoreCase))
                return;

            target.Fields.Add(new CustomSettingsField("__theme_picker", _themePicker));
            themeInserted = true;
        }

        foreach (var group in section.Groups ?? [])
        {
            var groupFields = group.FieldKeys
                .Select(key => fields.GetValueOrDefault(key))
                .Where(field => field is not null && !rendered.Contains(field.Key))
                .ToList();

            if (groupFields.Count == 0) continue;

            var viewModel = new SettingsGroupViewModel(
                group.Title,
                group.Description,
                YopetIcons.Resolve(group.Emoji, LucideIconKind.Puzzle));

            foreach (var field in groupFields)
            {
                viewModel.Fields.Add(AddField(field!));
                rendered.Add(field!.Key);
                MaybeInsertTheme(viewModel, field!);
            }

            _groups.Add(viewModel);
        }

        // 未归入任何分组的字段：放进一个无标题组（模板里会隐藏标题行）
        var ungrouped = new SettingsGroupViewModel("", null, LucideIconKind.Puzzle) { ShowHeader = false };
        foreach (var field in section.Fields)
        {
            if (!rendered.Contains(field.Key))
            {
                ungrouped.Fields.Add(AddField(field));
                MaybeInsertTheme(ungrouped, field);
            }
        }
        if (ungrouped.Fields.Count > 0) _groups.Add(ungrouped);

        if (!themeInserted && string.Equals(section.Key, "setting", StringComparison.OrdinalIgnoreCase))
        {
            var themeGroup = new SettingsGroupViewModel("", null, LucideIconKind.Palette) { ShowHeader = false };
            themeGroup.Fields.Add(new CustomSettingsField("__theme_picker", _themePicker));
            _groups.Add(themeGroup);
        }

        if (animate)
            MotionKit.Reveal(_groupsHost, 6, 0);

        renderWatch.Stop();
        _host.Logger.Info($"[设置中心] 渲染 {section.Key}：字段 {section.Fields.Count} 个，" +
                          $"分组 {_groups.Count} 个，{renderWatch.ElapsedMilliseconds} ms");
    }

    private SettingsFieldBase AddField(PluginConfigField field)
    {
        var currentValue = _host.GetConfig(field.Key) ?? field.DefaultValue ?? "";
        var viewModel = CreateField(field, currentValue);
        _fields[field.Key] = viewModel;
        return viewModel;
    }

    /// <summary>
    /// 把配置字段转成对应的 ViewModel —— 控件本身由 XAML 模板创建（见 SettingsSectionView.axaml），
    /// 这里只负责类型映射和需要宿主配合的副作用（浏览文件、切语言、切深色）。
    /// </summary>
    private SettingsFieldBase CreateField(PluginConfigField field, string currentValue)
    {
        var description = string.IsNullOrWhiteSpace(field.Description) && field.IsRequired
            ? _host.Localizer.Get("Localization.Dialogs.Required")
            : field.Description;

        switch (field.Type)
        {
            case PluginConfigFieldType.Password:
                return new PasswordSettingsField(field.Key)
                {
                    Label = field.Label, Description = description, Placeholder = field.Placeholder,
                    Text = currentValue,
                };

            case PluginConfigFieldType.Number:
                return new NumberSettingsField(field.Key)
                {
                    Label = field.Label, Description = description, Placeholder = field.Placeholder,
                    Minimum = (decimal)(field.MinValue ?? 0),
                    Maximum = (decimal)(field.MaxValue ?? 1_000_000_000),
                    Value = decimal.TryParse(currentValue, NumberStyles.Number, CultureInfo.InvariantCulture, out var value)
                        ? value
                        : (decimal)(field.MinValue ?? 0),
                };

            case PluginConfigFieldType.Boolean:
                return new BoolSettingsField(field.Key)
                {
                    Label = field.Label, Description = description,
                    InitialChecked = string.Equals(currentValue, "true", StringComparison.OrdinalIgnoreCase),
                    Toggled = field.Key == "st_dark_theme"
                        ? isDark =>
                        {
                            _host.SetConfig(field.Key, isDark ? "true" : "false");
                            _host.SetDarkTheme(isDark);
                        }
                        : null,
                };

            case PluginConfigFieldType.Dropdown when field.Options is { Count: > 0 }:
                return new DropdownSettingsField(field.Key)
                {
                    Label = field.Label, Description = description,
                    Placeholder = field.Placeholder ?? "Select an option",
                    Options = field.Options
                        .Select(option => new SelectOption(option.Value, option.Label))
                        .ToArray(),
                    InitialValue = currentValue,
                    AllowEmpty = field.Key == "st_font_family",
                    Selected = field.Key switch
                    {
                        "st_language" => language =>
                        {
                            _host.SetConfig(field.Key, language);
                            _host.SetLanguage(language);
                        },
                        "st_font_family" => fontFamily =>
                        {
                            _host.SetConfig(field.Key, fontFamily);
                            _host.SetFontFamily(fontFamily);
                        },
                        _ => null,
                    },
                };

            case PluginConfigFieldType.TextArea:
                return new TextAreaSettingsField(field.Key)
                {
                    Label = field.Label, Description = description, Placeholder = field.Placeholder,
                    Text = currentValue,
                    MinHeight = Math.Max(96, field.TextAreaRows * 28),
                };

            case PluginConfigFieldType.FilePath:
            case PluginConfigFieldType.FolderPath:
                return new PathSettingsField(field.Key)
                {
                    Label = field.Label, Description = description, Placeholder = field.Placeholder,
                    Text = currentValue,
                    Suffix = BuildBrowseButton(field),
                };

            case PluginConfigFieldType.CronExpression:
                return new CronSettingsField(field.Key)
                {
                    Label = field.Label, Description = description,
                    Placeholder = field.Placeholder ?? "*/10 * * * *",
                    Text = currentValue,
                    Presets = (field.CronPresets ?? DefaultCronPresets())
                        .Select(option => new SelectOption(option.Value, option.Label))
                        .ToArray(),
                };

            case PluginConfigFieldType.Color:
                return new TextSettingsField(field.Key)
                {
                    Label = field.Label, Description = description, Placeholder = "Color value",
                    Text = currentValue,
                };

            default:
                return new TextSettingsField(field.Key)
                {
                    Label = field.Label, Description = description, Placeholder = field.Placeholder,
                    Text = currentValue,
                };
        }
    }

    /// <summary>文件/文件夹选择的「浏览」按钮（需要页面级 TopLevel 才能打开选择器）。</summary>
    private Control BuildBrowseButton(PluginConfigField field)
    {
        var browse = YopetActions.Secondary("Browse", ControlSize.Small);
        browse.VerticalAlignment = VerticalAlignment.Center;
        browse.Margin = new Thickness(0, 4, 4, 4);
        browse.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is not { } topLevel) return;

            if (field.Type == PluginConfigFieldType.FolderPath)
            {
                var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(
                    new FolderPickerOpenOptions { AllowMultiple = false, Title = field.Label });
                if (folders.Count > 0 && _fields.GetValueOrDefault(field.Key) is PathSettingsField folder)
                    folder.Text = folders[0].Path.LocalPath;
            }
            else
            {
                var files = await topLevel.StorageProvider.OpenFilePickerAsync(
                    new FilePickerOpenOptions { AllowMultiple = false, Title = field.Label });
                if (files.Count > 0 && _fields.GetValueOrDefault(field.Key) is PathSettingsField file)
                    file.Text = files[0].Path.LocalPath;
            }
        };
        return browse;
    }

    private bool SaveCurrentSection(bool showStatus)
    {
        var section = _currentSection;
        if (section == null) return true;

        var values = section.Fields
            .GroupBy(field => field.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => _fields.GetValueOrDefault(group.Key)?.Read(),
                StringComparer.OrdinalIgnoreCase);

        var errors = new List<string>();
        foreach (var field in section.Fields)
        {
            if (field.IsRequired && string.IsNullOrWhiteSpace(values.GetValueOrDefault(field.Key)))
                errors.Add(string.Format(
                    _host.Localizer.Get("Localization.Dialogs.RequiredField"),
                    field.Label));
        }

        if (errors.Count == 0 && section.Validate is not null)
            errors = section.Validate(values);

        if (errors.Count > 0)
        {
            _status.Text = showStatus ? string.Join(Environment.NewLine, errors) : "";
            return false;
        }

        _host.SaveConfigValues(values);
        _status.Text = showStatus ? T("Saved") : "";
        return true;
    }

    private static List<PluginConfigOption> DefaultCronPresets() =>
    [
        new() { Label = "Every 5 minutes", Value = "*/5 * * * *" },
        new() { Label = "Every 10 minutes", Value = "*/10 * * * *" },
        new() { Label = "Every hour", Value = "0 * * * *" },
        new() { Label = "Every day at 9", Value = "0 9 * * *" },
        new() { Label = "Every Monday at 9", Value = "0 9 * * 1" },
    ];

    private sealed record SectionItem(PluginConfigSection Section)
    {
        public string Label => YopetIcons.DisplayText(Section.Title);

        public LucideIconKind Icon =>
            YopetIcons.Resolve(Section.Emoji, LucideIconKind.Puzzle);
    }
}
