using System.Windows;

namespace WwanSmsToolkit.Extensibility;

/// <summary>
/// 后续功能模块扩展接口。
/// 未来如需新增 eSIM 管理、基站小区监控、AT 指令终端、短信自动转发（Webhook/邮件）等功能，
/// 只需实现此接口并在 ModuleRegistry 中注册，主界面导航栏将自动挂载。
/// </summary>
public interface IWwanFeatureModule
{
    /// <summary>唯一模块 ID（如 "esim-manager", "sms-forwarder"）</summary>
    string Id { get; }

    /// <summary>界面显示名称</summary>
    string DisplayName { get; }

    /// <summary>模块简介</summary>
    string Description { get; }

    /// <summary>Segoe Fluent Icons 图标字形（如 "\uE701"）</summary>
    string IconGlyph { get; }

    /// <summary>导航排序权重（越小越靠前）</summary>
    int Order { get; }

    /// <summary>模块版本</summary>
    string Version { get; }

    /// <summary>初始化模块，注入宿主核心服务</summary>
    void Initialize(IWwanHostContext hostContext);

    /// <summary>创建该模块的 WPF 视图控件，嵌入主窗口内容区</summary>
    UIElement CreateView();

    /// <summary>当模块视图被激活时回调</summary>
    void OnActivated() { }

    /// <summary>程序退出时释放资源</summary>
    void Shutdown() { }
}
