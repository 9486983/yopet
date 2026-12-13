using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;

namespace yopet.Views;

/// <summary>
/// 列表行（XAML 版）：排版在 <c>ListRowView.axaml</c>，文本与操作按钮由 <see cref="ListDialog"/> 注入。
///
/// 点击语义保持不变：**只有文字区**触发选中，点右侧操作按钮不会顺手关掉弹窗。
/// </summary>
public partial class ListRowView : UserControl
{
    private string _title = "";
    private string _subtitle = "";

    public ListRowView()
    {
        InitializeComponent();

        ArcTokens.Bind(TitleBlock, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);
        ArcTokens.Bind(TitleBlock, TextBlock.FontSizeProperty, ArcDesignTokenKind.TypeSM);
        ArcTokens.Bind(SubtitleBlock, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextSecondary);
        ArcTokens.Bind(SubtitleBlock, TextBlock.FontSizeProperty, ArcDesignTokenKind.TypeXS);

        TextArea.PointerPressed += (_, _) => Clicked?.Invoke();
    }

    /// <summary>点文字区时触发（选中/关闭由调用方决定）。</summary>
    public event Action? Clicked;

    public string Title
    {
        get => _title;
        set
        {
            _title = value;
            TitleBlock.Text = value;
            if (!string.IsNullOrEmpty(value))
                ToolTip.SetTip(TitleBlock, value);
        }
    }

    public string Subtitle
    {
        get => _subtitle;
        set
        {
            _subtitle = value;
            SubtitleBlock.Text = value;
            SubtitleBlock.IsVisible = !string.IsNullOrWhiteSpace(value);
        }
    }

    /// <summary>右侧操作区（按钮/下拉菜单，由 ListDialog 用 YopetActions 构造以套用主题色）。</summary>
    public Control? Actions
    {
        get => ActionArea.Children.Count > 0 ? ActionArea : null;
        set
        {
            ActionArea.Children.Clear();
            if (value is { } control) ActionArea.Children.Add(control);
        }
    }

    /// <summary>直接往操作区追加一个控件。</summary>
    public void AddAction(Control control) => ActionArea.Children.Add(control);
}
