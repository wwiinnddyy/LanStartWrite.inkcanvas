using FluentJalium.Controls;
using Jalium.UI;
using Jalium.UI.Automation;
using Jalium.UI.Controls;

namespace LanStartWrite.Inkcanvas.Slideshow;

internal sealed record SlideShowLinkDescriptor(SlideShowLinkMode Mode, string Name, string Description)
{
    internal bool Available => Mode == SlideShowLinkMode.BuiltIn || SlideShowLinkProviders.IsRegistered(Mode);
}

internal static class SlideShowLinkCatalog
{
    internal static IReadOnlyList<SlideShowLinkDescriptor> Entries { get; } =
    [
        new(SlideShowLinkMode.BuiltIn, "内置联动", "自动连接 Windows 上正在放映的 PowerPoint 或 WPS 演示。"),
        new(SlideShowLinkMode.PowerLink, "Power Link", "由 Power Link 提供放映状态与控制。需要安装对应适配器。"),
        new(SlideShowLinkMode.Pptmon, "pptmon", "由 pptmon 提供放映状态与控制。需要安装对应适配器。"),
    ];
    internal static IReadOnlyList<string> ChoiceLabels { get; } = [.. Entries.Select(e => e.Name)];
    internal static SlideShowLinkDescriptor For(SlideShowLinkMode mode) => Entries.FirstOrDefault(e => e.Mode == mode) ?? Entries[0];

    internal static ISlideShowLink Create(SlideShowLinkMode mode)
    {
        if (mode != SlideShowLinkMode.BuiltIn)
            return SlideShowLinkProviders.Create(mode) ?? new UnavailableSlideShowLink(For(mode).Name);
#if WINDOWS || WINDOWS_COM
        return OperatingSystem.IsWindows() ? new ComSlideShowLink() : new PlatformSlideShowLink();
#else
        return new ComSlideShowLink();
#endif
    }

    internal static void BuildModeSettings(SlideShowLinkMode mode, StackPanel target, Action onModeChanged)
    {
        target.Children.Clear();
        var descriptor = For(mode);
        if (mode == SlideShowLinkMode.BuiltIn)
            target.Children.Add(Row("连接演示程序", "开始放映后自动出现批注与翻页控件。Office 与 WPS 同时打开时，跟随正在放映的窗口。"));
        else
            target.Children.Add(Row(descriptor.Available ? "适配器已接入" : "适配器尚未安装",
                descriptor.Available ? $"{descriptor.Name} 将提供放映状态与翻页控制。"
                    : $"已为 {descriptor.Name} 预留接入接口。当前尚未安装适配器，请选择内置联动使用放映批注。"));

        AddSwitch("自动跟随放映", "检测到开始放映时自动进入批注，结束时自动收起。中途切到白板后，可以继续使用白板。",
            AppPreferences.Current.SlideShowAutoFollow, value => AppPreferences.Update(AppPreferences.Current with { SlideShowAutoFollow = value }));
        AddSwitch("记住逐页批注", "将已保存课件的批注保存在本机，下次放映时恢复。未保存的课件只在本次使用期间记忆。",
            AppPreferences.Current.SlideShowRememberInk, value => AppPreferences.Update(AppPreferences.Current with { SlideShowRememberInk = value }));
        AddSwitch("鼠标模式显示批注", "切到鼠标模式后仍显示这一页的笔迹，点击和触摸交给演示程序。",
            AppPreferences.Current.SlideShowShowInkInMouseMode, value => AppPreferences.Update(AppPreferences.Current with { SlideShowShowInkInMouseMode = value }));

        void AddSwitch(string title, string body, bool value, Action<bool> change)
        {
            var toggle = new FluentToggleSwitch { IsChecked = value };
            AutomationProperties.SetName(toggle, title);
            toggle.Checked += (_, _) => change(true);
            toggle.Unchecked += (_, _) => change(false);
            target.Children.Add(Row(title, body, toggle));
        }
    }

    internal static FrameworkElement Row(string title, string body, FrameworkElement? action = null)
    {
        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var heading = new TextBlock { Text = title };
        heading.SetResourceReference(TextBlock.StyleProperty, "BodyTextBlockStyle");
        var help = new TextBlock { Text = body, TextWrapping = TextWrapping.Wrap };
        help.SetResourceReference(TextBlock.StyleProperty, "HelperTextStyle");
        left.Children.Add(heading);
        left.Children.Add(help);

        var row = new FluentSettingsRow { MinWidth = 0, StackAtWidth = 420 };
        row.Children.Add(left);
        if (action is not null)
        {
            action.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(action);
        }

        var card = new Border { Child = row };
        card.SetResourceReference(Control.StyleProperty, "SettingsCardStyle");
        return card;
    }
}

internal sealed class UnavailableSlideShowLink(string name) : ISlideShowLink
{
    public string DisplayName => name;
    public SlideShowLinkReport Probe() => new(SlideShowAvailability.NotImplemented, $"{name} 适配器尚未安装，请选择内置联动。");
    public SlideShowCommandResult Execute(SlideShowCommand command) => SlideShowCommandResult.Failure($"{name} 适配器尚未安装。");
    public void Dispose() { }
}

internal sealed class PlatformSlideShowLink : ISlideShowLink
{
    public string DisplayName => "内置联动";
    public SlideShowLinkReport Probe() => new(SlideShowAvailability.HostUnreachable, "内置联动仅支持 Windows。");
    public SlideShowCommandResult Execute(SlideShowCommand command) => SlideShowCommandResult.Failure("内置联动仅支持 Windows。");
    public void Dispose() { }
}
