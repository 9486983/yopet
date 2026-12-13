using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using TKCode.Arc;
using TKCode.Arc.Icons.Lucide;

namespace yopet.Views;

/// <summary>设置分组：标题 + 若干字段，绑定到 XAML 的 ItemsControl。</summary>
public sealed class SettingsGroupViewModel(string title, string? description, LucideIconKind icon)
{
    /// <summary>未分组字段没有标题，模板里据此隐藏分组标题行。</summary>
    public bool ShowHeader { get; init; } = true;

    public string Title { get; } = title;
    public string? Description { get; } = description;
    public LucideIconKind Icon { get; } = icon;

    public ObservableCollection<SettingsFieldBase> Fields { get; } = [];
}

/// <summary>
/// 设置字段基类。每种字段类型对应一份 XAML 模板（见 <c>SettingsSectionView.axaml</c>），
/// 值通过双向绑定落到 <see cref="Read"/>，保存时按它回写配置。
/// </summary>
public abstract class SettingsFieldBase(string key) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public string Key { get; } = key;
    public string? Label { get; init; }
    public string? Description { get; init; }
    public string? Placeholder { get; init; }

    /// <summary>把当前值转成配置字符串。</summary>
    public abstract string? Read();

    protected void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    protected bool Set<T>(ref T storage, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(storage, value)) return false;
        storage = value;
        Raise(name);
        return true;
    }
}

/// <summary>单行文本（默认 / 颜色等）。</summary>
public sealed class TextSettingsField(string key) : SettingsFieldBase(key)
{
    private string _text = "";

    public string Text
    {
        get => _text;
        set { if (Set(ref _text, value ?? "")) Changed?.Invoke(this); }
    }

    public Action<TextSettingsField>? Changed { get; init; }

    public override string? Read() => Text;
}

/// <summary>密码框。</summary>
public sealed class PasswordSettingsField(string key) : SettingsFieldBase(key)
{
    private string _text = "";

    public string Text
    {
        get => _text;
        set => Set(ref _text, value ?? "");
    }

    public override string? Read() => Text;
}

/// <summary>数字。</summary>
public sealed class NumberSettingsField(string key) : SettingsFieldBase(key)
{
    private decimal _value;

    public decimal Value
    {
        get => _value;
        set => Set(ref _value, value);
    }

    public decimal Minimum { get; init; }
    public decimal Maximum { get; init; } = 1_000_000_000;

    public override string? Read() => Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>开关。</summary>
public sealed class BoolSettingsField(string key) : SettingsFieldBase(key)
{
    private bool _isChecked;
    private bool _initialChecked;

    /// <summary>配置里的初始值；绑定写回同一个值时不触发副作用（同上：避免重建循环）。</summary>
    public bool InitialChecked
    {
        get => _initialChecked;
        init
        {
            _initialChecked = value;
            _isChecked = value;
        }
    }

    public bool IsChecked
    {
        get => _isChecked;
        // 同值写回不会进来（Set 已过滤），所以这里就是「用户真的改了」
        set { if (Set(ref _isChecked, value)) Toggled?.Invoke(value); }
    }

    public Action<bool>? Toggled { get; init; }

    public override string? Read() => IsChecked ? "true" : "false";
}

/// <summary>下拉选择。</summary>
public sealed class DropdownSettingsField(string key) : SettingsFieldBase(key)
{
    private string? _selectedValue;
    private string? _initialValue;

    public SelectOption[] Options { get; init; } = [];

    /// <summary>允许空值（例如「默认字体」），空值也会触发 <see cref="Selected"/>。</summary>
    public bool AllowEmpty { get; init; }

    /// <summary>
    /// 从配置读到的初始值。**只有用户改动才触发 <see cref="Selected"/>**：
    /// 控件在绑定时会先写 null 再写回初始值，如果那时也回调，
    /// 「语言」这种会立刻 SetLanguage → LanguageChanged → 页面重建 → 再绑定 → 再回调，
    /// 就是死循环（实测一秒内重建 1789 次，整个 UI 卡死）。
    /// </summary>
    public string? InitialValue
    {
        get => _initialValue;
        init
        {
            _initialValue = value;
            _selectedValue = value;
        }
    }

    public string? SelectedValue
    {
        get => _selectedValue;
        set
        {
            if (!Set(ref _selectedValue, value)) return;
            if (!AllowEmpty && value is not { Length: > 0 }) return;
            if (string.Equals(value, _initialValue, StringComparison.Ordinal)) return;

            _initialValue = value;
            Selected?.Invoke(value ?? "");
        }
    }

    public Action<string>? Selected { get; init; }

    public override string? Read() => SelectedValue;
}

/// <summary>多行文本。</summary>
public sealed class TextAreaSettingsField(string key) : SettingsFieldBase(key)
{
    private string _text = "";

    public string Text
    {
        get => _text;
        set => Set(ref _text, value ?? "");
    }

    public double MinHeight { get; init; } = 96;

    public override string? Read() => Text;
}

/// <summary>文件 / 文件夹路径：输入框 + 右侧浏览按钮（按钮由页面提供，需要 TopLevel）。</summary>
public sealed class PathSettingsField(string key) : SettingsFieldBase(key)
{
    private string _text = "";

    public string Text
    {
        get => _text;
        set => Set(ref _text, value ?? "");
    }

    /// <summary>浏览按钮（<c>StorageProvider</c> 只有页面能拿到，所以在页面里构造）。</summary>
    public Control? Suffix { get; init; }

    public override string? Read() => Text;
}

/// <summary>Cron 表达式：输入框 + 预设下拉。</summary>
public sealed class CronSettingsField(string key) : SettingsFieldBase(key)
{
    private string _text = "";
    private string? _presetValue;

    public string Text
    {
        get => _text;
        set => Set(ref _text, value ?? "");
    }

    public SelectOption[] Presets { get; init; } = [];

    public string? PresetValue
    {
        get => _presetValue;
        set
        {
            if (!Set(ref _presetValue, value)) return;
            if (value is { Length: > 0 }) Text = value;
        }
    }

    public override string? Read() => Text;
}

/// <summary>没有专属模板的字段（例如主题选择器）：直接给控件。</summary>
public sealed class CustomSettingsField(string key, Control editor) : SettingsFieldBase(key)
{
    public Control Editor { get; } = editor;

    public override string? Read() => null;
}
