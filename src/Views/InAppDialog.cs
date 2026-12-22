using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using R18MediaLibrary.Core;

namespace R18MediaLibrary.Views;

/// <summary>
/// 程序内模态对话框：在所属窗口的 AdornerLayer 上覆盖渲染，替代系统 MessageBox（不再弹出程序外窗口）。
/// 通过嵌套消息泵（DispatcherFrame）实现与 MessageBox 一致的"阻塞到用户操作"语义。
/// </summary>
public static class InAppDialog
{
    /// <summary>提示信息（仅"确定"）。</summary>
    public static void Info(DependencyObject? owner, string message, string title) =>
        Show(owner, message, title, yesNo: false);

    /// <summary>警告信息（仅"确定"）。样式同 Info，仅语义区分。</summary>
    public static void Warn(DependencyObject? owner, string message, string title) =>
        Show(owner, message, title, yesNo: false);

    /// <summary>
    /// 确认对话框（同 Web uiConfirm）：按钮为 [取消][okText ?? 确定]，取消在左、确定在右，返回是否点了确定。
    /// title 一般写「确认」；危险操作（删除 / 移除 / 清空 / 退出登录…）的 okText 写动作词，并传 danger=true——
    /// 确定键画成红色危险按钮、初始焦点落在「取消」上、回车不再直接确认，要实打实点那颗按钮。
    /// 点遮罩或 Esc = 取消。
    /// </summary>
    public static bool Confirm(DependencyObject? owner, string message, string title, bool danger = false, string? okText = null) =>
        Show(owner, message, title, yesNo: true, danger, okText);

    /// <summary>
    /// 卡片式多选一（对齐 Web uiChoice，样式同媒体库选择器的 .pk-card）：每个选项一张卡（图标 · 名称 · 说明一行），
    /// 点卡即选，不另设确定 / 取消按钮；点遮罩或 Esc 即取消。返回所选项的 Key，取消返回 null。
    /// </summary>
    public static string? Pick(DependencyObject? owner, string title, string? message,
        params (string Key, string Icon, string Name, string Sub)[] choices)
    {
        string? picked = null;
        var shown = OverlayHost.ShowModal(owner, close =>
        {
            var dim = new Grid { Background = new SolidColorBrush(Color.FromArgb(0x8C, 0, 0, 0)), Focusable = true };
            var panel = new StackPanel();
            panel.Children.Add(new TextBlock
            {
                Text = title, FontWeight = FontWeights.SemiBold, FontSize = 16,
                Foreground = Res("TextBrush", Brushes.White), TextTrimming = TextTrimming.CharacterEllipsis,
            });
            if (!string.IsNullOrEmpty(message))
                panel.Children.Add(new TextBlock
                {
                    Text = message, TextWrapping = TextWrapping.Wrap, LineHeight = 22.4,
                    Foreground = Res("TextBrush", Brushes.White), Margin = new Thickness(0, 12, 0, 0),
                });
            // 一行排完所有选项（Web: grid-template-columns: repeat(n, 1fr)）；卡片自带 5 外边距 = gap 10
            var grid = new System.Windows.Controls.Primitives.UniformGrid
            {
                Rows = 1, Columns = Math.Max(1, choices.Length), Margin = new Thickness(-5, 9, -5, -5),
            };
            foreach (var c in choices)
            {
                var key = c.Key;
                grid.Children.Add(PickCard(c.Icon, c.Name, c.Sub, null, () =>
                {
                    picked = key;
                    close(true);
                }, minHeight: 110));
            }
            panel.Children.Add(grid);
            dim.Children.Add(new Border
            {
                Background = Res("CardBrush", Brushes.Black),
                BorderBrush = Res("BorderBrush", Brushes.Gray),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(20),
                MinWidth = 340,
                MaxWidth = 360,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = panel,
            });
            dim.KeyDown += (_, e) =>
            {
                if (e.Key != Key.Escape)
                    return;
                close(false);
                e.Handled = true;
            };
            return dim;
        });
        if (shown == null)
        {
            // 兜底：无覆盖层时退回系统弹窗，是 = 第一项、否 = 第二项
            var r = MessageBox.Show(message ?? "", title,
                choices.Length > 1 ? MessageBoxButton.YesNoCancel : MessageBoxButton.OKCancel);
            if ((r == MessageBoxResult.Yes || r == MessageBoxResult.OK) && choices.Length > 0)
                return choices[0].Key;
            if (r == MessageBoxResult.No && choices.Length > 1)
                return choices[1].Key;
            return null;
        }
        return shown == true ? picked : null;
    }

    /// <summary>
    /// 可点击的选项卡片（Web .pk-card）：居中的图标 / 名称 / 说明，悬停描边与底色提亮，点击（左键抬起）即选。
    /// 卡片自带 5 的外边距，排进网格即 Web 的 gap 10。<see cref="Pick"/> 与 DownTargetDialog 共用。
    /// </summary>
    internal static Border PickCard(string? icon, string name, string? sub, string? tip, Action onClick, double minHeight = 84)
    {
        var baseBrush = new SolidColorBrush(Color.FromArgb(10, 255, 255, 255));
        var hoverBrush = new SolidColorBrush(Color.FromArgb(20, 255, 255, 255));
        var line = Res("BorderBrush", Brushes.Gray);
        var accent = Res("AccentBrush", Brushes.SteelBlue);
        var card = new Border
        {
            Background = baseBrush,
            BorderBrush = line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 14, 8, 14),
            Margin = new Thickness(5),
            MinHeight = minHeight,
            Cursor = Cursors.Hand,
            ToolTip = tip,
        };
        var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        if (!string.IsNullOrEmpty(icon))
            panel.Children.Add(new TextBlock
            {
                Text = icon,
                FontSize = 26,
                Foreground = Res("TextBrush", Brushes.White),
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 0, 0, 6),
            });
        panel.Children.Add(new TextBlock
        {
            Text = name,
            FontWeight = FontWeights.Medium,
            FontSize = 13,
            Foreground = Res("TextBrush", Brushes.White),
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
        });
        if (!string.IsNullOrEmpty(sub))
            panel.Children.Add(new TextBlock
            {
                Text = sub,
                Foreground = Res("CaptionBrush", Brushes.Gray),
                FontSize = 11,
                Margin = new Thickness(0, 6, 0, 0),
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
            });
        card.Child = panel;
        card.MouseEnter += (_, _) => { card.Background = hoverBrush; card.BorderBrush = accent; };
        card.MouseLeave += (_, _) => { card.Background = baseBrush; card.BorderBrush = line; };
        card.MouseLeftButtonUp += (_, _) => onClick();
        return card;
    }

    /// <summary>
    /// 多按钮选择对话框（程序内覆盖层）。返回被点击按钮的索引；点遮罩 / Esc 返回 -1。
    /// buttons[0] 使用主按钮样式。rememberText 非空时额外显示一个复选框，其勾选状态经 out remember 返回。
    /// </summary>
    public static int Choose(DependencyObject? owner, string message, string title,
        string[] buttons, out bool remember, string? rememberText = null)
    {
        var checkBox = rememberText != null ? new CheckBox
        {
            Content = rememberText,
            Foreground = Res("TextBrush", Brushes.White),
            Margin = new Thickness(0, 18, 0, 0),
        } : null;

        var window = ResolveWindow(owner);
        var root = window?.Content as UIElement;
        var layer = root != null ? AdornerLayer.GetAdornerLayer(root) : null;
        if (layer == null || root == null)
        {
            remember = false;   // 兜底：无覆盖层时退回系统弹窗（丢弃"记住选择"能力）
            var r = MessageBox.Show(message, title, MessageBoxButton.YesNoCancel);
            return r switch
            {
                MessageBoxResult.Yes => 0,
                MessageBoxResult.No => buttons.Length > 1 ? 1 : -1,
                _ => -1,
            };
        }

        var result = -1;
        var frame = new DispatcherFrame();
        OverlayAdorner? adorner = null;

        void Close(int index)
        {
            if (adorner == null)
                return;
            result = index;
            layer.Remove(adorner);
            adorner = null;
            frame.Continue = false;
        }

        var overlay = BuildChoiceOverlay(title, message, buttons, checkBox, Close);
        adorner = new OverlayAdorner(root, overlay);
        layer.Add(adorner);
        overlay.Loaded += (_, _) => Keyboard.Focus(overlay);
        overlay.Focus();

        Dispatcher.PushFrame(frame);
        remember = checkBox?.IsChecked == true;
        return result;
    }

    private static FrameworkElement BuildChoiceOverlay(
        string title, string message, string[] buttons, CheckBox? checkBox, Action<int> close)
    {
        var dim = new Grid
        {
            Background = new SolidColorBrush(Color.FromArgb(0x8C, 0, 0, 0)),
            Focusable = true,
        };
        var card = new Border
        {
            Background = Res("CardBrush", Brushes.Black),
            BorderBrush = Res("BorderBrush", Brushes.Gray),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(20),
            MinWidth = 340,
            MaxWidth = 360,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock
        {
            Text = title,
            FontWeight = FontWeights.SemiBold,
            FontSize = 16,
            Foreground = Res("TextBrush", Brushes.White),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        panel.Children.Add(new TextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Res("TextBrush", Brushes.White),
            Margin = new Thickness(0, 12, 0, 0),
            LineHeight = 22.4,
        });
        if (checkBox != null)
            panel.Children.Add(checkBox);

        var buttonBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 18, 0, 0),
        };
        // buttons[0] 是主按钮：倒序排，让它落在最右（Web .modal-btns：取消在左、确定在右）
        for (var i = buttons.Length - 1; i >= 0; i--)
        {
            var index = i;
            var button = MakeButton(buttons[i], primary: i == 0);
            if (i < buttons.Length - 1)
                button.Margin = new Thickness(8, 0, 0, 0);
            button.Click += (_, _) => close(index);
            buttonBar.Children.Add(button);
        }
        panel.Children.Add(buttonBar);

        card.Child = panel;
        dim.Children.Add(card);
        dim.MouseLeftButtonDown += (_, e) => { if (e.OriginalSource == dim) close(-1); };   // 点遮罩 = 取消（同 Web）
        dim.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                close(-1);
                e.Handled = true;
            }
        };
        return dim;
    }

    /// <summary>文本输入对话框（程序内覆盖层）：确定返回输入文本，取消返回 null。</summary>
    public static string? Prompt(DependencyObject? owner, string message, string title, string defaultValue = "")
    {
        string? value = null;
        var shown = OverlayHost.ShowModal(owner,
            close => BuildPrompt(title, message, defaultValue, v => value = v, close));
        if (shown == null)
        {
            // 兜底：无法定位窗口 AdornerLayer 时退回系统输入窗口
            var dialog = new InputDialog(title, message);
            if (owner != null && Window.GetWindow(owner) is { } w)
                dialog.Owner = w;
            return dialog.ShowDialog() == true ? dialog.Value : null;
        }
        return shown == true ? value : null;
    }

    /// <summary>
    /// 多字段表单（程序内覆盖层，对齐 Web 的 uiForm）：每个字段一行标签 + 一行输入框。
    /// 确定返回各字段的值（与 <paramref name="fields"/> 同序），取消返回 null。
    /// 回车在最后一个输入框上即确定，其余输入框上跳到下一个。
    /// </summary>
    public static string[]? Form(DependencyObject? owner, string title, string message,
        (string Label, string Value)[] fields, string? okText = null) =>
        Form(owner, title, message, fields.Select(f => (f.Label, f.Value, (FormOption[]?)null)).ToArray(), okText);

    /// <summary>表单里下拉框的一个选项：Value 为返回值，Label 为显示文字。</summary>
    public readonly record struct FormOption(string Value, string Label);

    /// <summary>
    /// 多字段表单，字段带 Options 时画下拉框（对齐 Web uiForm 的 options），返回所选项的 Value。
    /// multi[i] 为 true 的字段改画一组复选框（对齐 Web uiForm 的 checks）：Value 与返回值都是逗号分隔的所选 Value。
    /// </summary>
    public static string[]? Form(DependencyObject? owner, string title, string message,
        (string Label, string Value, FormOption[]? Options)[] fields, string? okText = null, bool[]? multi = null)
    {
        var inputs = fields.Select((f, i) => f.Options is { } opts
            ? multi is { } m && i < m.Length && m[i]
                ? MultiChecks(opts, f.Value)
                : (Control)new ComboBox
                {
                    ItemsSource = opts, DisplayMemberPath = nameof(FormOption.Label), SelectedValuePath = nameof(FormOption.Value),
                    SelectedValue = f.Value,
                }
            : new TextBox { Text = f.Value }).ToArray();
        var shown = OverlayHost.ShowModal(owner, close =>
        {
            var dim = new Grid { Background = new SolidColorBrush(Color.FromArgb(0x8C, 0, 0, 0)), Focusable = true };
            var panel = new StackPanel();
            panel.Children.Add(new TextBlock
            {
                Text = title, FontWeight = FontWeights.SemiBold, FontSize = 16,
                Foreground = Res("TextBrush", Brushes.White), TextTrimming = TextTrimming.CharacterEllipsis,
            });
            if (message.Length > 0)
                panel.Children.Add(new TextBlock
                {
                    Text = message, TextWrapping = TextWrapping.Wrap,
                    Foreground = Res("TextBrush", Brushes.White), Margin = new Thickness(0, 12, 0, 0),
                });
            for (var i = 0; i < fields.Length; i++)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = fields[i].Label, Foreground = Res("CaptionBrush", Brushes.Gray), FontSize = 13,
                    Margin = new Thickness(0, 12, 0, 4), TextWrapping = TextWrapping.Wrap,
                });
                var input = inputs[i];
                var next = i + 1 < inputs.Length ? inputs[i + 1] : null;
                input.KeyDown += (_, e) =>
                {
                    if (e.Key != Key.Enter)
                        return;
                    if (next != null)
                        next.Focus();
                    else
                        close(true);
                    e.Handled = true;
                };
                panel.Children.Add(input);
            }
            if (inputs.Length > 0)
                inputs[0].Loaded += (_, _) => { inputs[0].Focus(); (inputs[0] as TextBox)?.SelectAll(); };

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 18, 0, 0),
            };
            var cancel = MakeButton(I18n.Tr("取消"), primary: false);
            cancel.Click += (_, _) => close(false);
            buttons.Children.Add(cancel);
            var ok = MakeButton(okText ?? I18n.Tr("保存"), primary: true);
            ok.Margin = new Thickness(8, 0, 0, 0);
            ok.Click += (_, _) => close(true);
            buttons.Children.Add(ok);
            panel.Children.Add(buttons);

            dim.Children.Add(new Border
            {
                Background = Res("CardBrush", Brushes.Black),
                BorderBrush = Res("BorderBrush", Brushes.Gray),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(20),
                Width = 360,   // 同 Web .overlay .card2 的 max-width
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = panel,
            });
            dim.KeyDown += (_, e) =>
            {
                if (e.Key != Key.Escape)
                    return;
                close(false);
                e.Handled = true;
            };
            return dim;
        });
        return shown == true
            ? inputs.Select(c => c switch
            {
                ComboBox cb => cb.SelectedValue as string ?? "",
                TextBox tb => tb.Text,
                _ => string.Join(",", ((WrapPanel)((ContentControl)c).Content).Children.OfType<CheckBox>()
                    .Where(x => x.IsChecked == true).Select(x => (string)x.Tag)),
            }).ToArray()
            : null;
    }

    /// <summary>表单里的一组复选框（包一层 ContentControl 好与其它输入框同列 Control）；value 为逗号分隔的已选 Value。</summary>
    private static Control MultiChecks(FormOption[] options, string value)
    {
        var picked = new System.Collections.Generic.HashSet<string>(value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            StringComparer.OrdinalIgnoreCase);
        var wrap = new WrapPanel();
        foreach (var o in options)
            wrap.Children.Add(new CheckBox
            {
                Content = o.Label, Tag = o.Value, IsChecked = picked.Contains(o.Value),
                Margin = new Thickness(0, 2, 12, 2),
            });
        return new ContentControl { Content = wrap, Focusable = false, IsTabStop = false };
    }

    private static FrameworkElement BuildPrompt(
        string title, string message, string defaultValue, Action<string> onAccept, Action<bool> close)
    {
        var dim = new Grid
        {
            Background = new SolidColorBrush(Color.FromArgb(0x8C, 0, 0, 0)),
            Focusable = true,
        };
        var card = new Border
        {
            Background = Res("CardBrush", Brushes.Black),
            BorderBrush = Res("BorderBrush", Brushes.Gray),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(20),
            MinWidth = 340,
            MaxWidth = 360,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock
        {
            Text = title,
            FontWeight = FontWeights.SemiBold,
            FontSize = 16,
            Foreground = Res("TextBrush", Brushes.White),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        panel.Children.Add(new TextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Res("TextBrush", Brushes.White),
            Margin = new Thickness(0, 14, 0, 8),
        });
        var input = new TextBox { Text = defaultValue };
        input.Loaded += (_, _) => { input.Focus(); input.SelectAll(); };
        panel.Children.Add(input);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 18, 0, 0),
        };
        var cancel = MakeButton(I18n.Tr("取消"), primary: false);
        cancel.Click += (_, _) => close(false);
        buttons.Children.Add(cancel);
        var ok = MakeButton(I18n.Tr("确定"), primary: true);
        ok.Margin = new Thickness(8, 0, 0, 0);
        ok.Click += (_, _) => { onAccept(input.Text); close(true); };
        buttons.Children.Add(ok);
        panel.Children.Add(buttons);

        card.Child = panel;
        dim.Children.Add(card);
        dim.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                onAccept(input.Text);
                close(true);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                close(false);
                e.Handled = true;
            }
        };
        return dim;
    }

    private static bool Show(DependencyObject? owner, string message, string title, bool yesNo, bool danger = false,
        string? okText = null)
    {
        var window = ResolveWindow(owner);
        var root = window?.Content as UIElement;
        var layer = root != null ? AdornerLayer.GetAdornerLayer(root) : null;
        if (layer == null || root == null)
        {
            // 兜底：无法定位窗口 AdornerLayer 时退回系统弹窗，保证功能不丢失
            var r = MessageBox.Show(message, title,
                yesNo ? MessageBoxButton.YesNo : MessageBoxButton.OK);
            return r is MessageBoxResult.Yes or MessageBoxResult.OK;
        }

        var result = false;
        var frame = new DispatcherFrame();
        OverlayAdorner? adorner = null;

        void Close(bool value)
        {
            if (adorner == null)
                return;
            result = value;
            layer.Remove(adorner);
            adorner = null;
            frame.Continue = false;
        }

        var overlay = BuildOverlay(title, message, yesNo, Close, danger, okText, out var focusTarget);
        adorner = new OverlayAdorner(root, overlay);
        layer.Add(adorner);
        overlay.Loaded += (_, _) => Keyboard.Focus(focusTarget);
        overlay.Focus();

        Dispatcher.PushFrame(frame);
        return result;
    }

    private static FrameworkElement BuildOverlay(string title, string message, bool yesNo, Action<bool> close,
        bool danger, string? okText, out IInputElement focusTarget)
    {
        var dim = new Grid
        {
            Background = new SolidColorBrush(Color.FromArgb(0x8C, 0, 0, 0)),
            Focusable = true,
        };

        var card = new Border
        {
            Background = Res("CardBrush", Brushes.Black),
            BorderBrush = Res("BorderBrush", Brushes.Gray),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(20),
            MinWidth = 340,
            MaxWidth = 360,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock
        {
            Text = title,
            FontWeight = FontWeights.SemiBold,
            FontSize = 16,
            Foreground = Res("TextBrush", Brushes.White),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        panel.Children.Add(new TextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Res("TextBrush", Brushes.White),
            Margin = new Thickness(0, 12, 0, 0),
            LineHeight = 22.4,
        });

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 18, 0, 0),
        };
        // 同 Web uiModal：[取消][确定]，取消在左、确定在右
        focusTarget = dim;
        if (yesNo)
        {
            var cancel = MakeButton(I18n.Tr("取消"), primary: false);
            cancel.Click += (_, _) => close(false);
            buttons.Children.Add(cancel);
            var ok = MakeButton(okText ?? I18n.Tr("确定"), primary: !danger);
            if (danger && Application.Current?.TryFindResource("DangerButton") is Style dangerStyle)
                ok.Style = dangerStyle;
            ok.Margin = new Thickness(8, 0, 0, 0);
            ok.Click += (_, _) => close(true);
            buttons.Children.Add(ok);
            if (danger)
                focusTarget = cancel;   // 危险操作：初始焦点落在「取消」（同 Web）
        }
        else
        {
            var ok = MakeButton(okText ?? I18n.Tr("确定"), primary: true);
            ok.Click += (_, _) => close(true);
            buttons.Children.Add(ok);
        }
        panel.Children.Add(buttons);
        card.Child = panel;
        dim.Children.Add(card);

        // 点遮罩 = 取消（同 Web core.js 的 #modal click）；提示框则是关闭
        dim.MouseLeftButtonDown += (_, e) => { if (e.OriginalSource == dim) close(!yesNo); };
        dim.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && !danger)
            {
                close(true);   // 回车=确定/是（危险操作不认回车，免得连按 / 按住回车就删掉东西）
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                close(!yesNo);  // Esc：确认框=否；提示框=关闭
                e.Handled = true;
            }
        };
        return dim;
    }

    private static Button MakeButton(string text, bool primary)
    {
        var button = new Button { Content = text };
        if (primary && Application.Current?.TryFindResource("AccentButton") is Style accent)
            button.Style = accent;
        return button;
    }

    private static Brush Res(string key, Brush fallback) =>
        Application.Current?.TryFindResource(key) as Brush ?? fallback;

    private static Window? ResolveWindow(DependencyObject? owner)
    {
        if (owner != null && Window.GetWindow(owner) is { } w)
            return w;
        return Application.Current?.Windows.OfType<Window>().FirstOrDefault(x => x.IsActive)
               ?? Application.Current?.MainWindow;
    }

    /// <summary>把对话框覆盖层铺满被装饰元素（整窗）的简易 Adorner。</summary>
    private sealed class OverlayAdorner : Adorner
    {
        private readonly VisualCollection _visuals;
        private readonly FrameworkElement _child;

        public OverlayAdorner(UIElement adornedElement, FrameworkElement child) : base(adornedElement)
        {
            _child = child;
            _visuals = new VisualCollection(this) { child };
        }

        protected override int VisualChildrenCount => _visuals.Count;

        protected override Visual GetVisualChild(int index) => _visuals[index];

        protected override Size MeasureOverride(Size constraint)
        {
            var size = AdornedElement is FrameworkElement fe
                ? new Size(fe.ActualWidth, fe.ActualHeight)
                : constraint;
            _child.Measure(size);
            return size;
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            _child.Arrange(new Rect(finalSize));
            return finalSize;
        }
    }
}
